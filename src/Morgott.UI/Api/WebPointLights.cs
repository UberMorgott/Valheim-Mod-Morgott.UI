using System.Collections.Generic;
using HarmonyLib;
using Morgott.Core;
using UnityEngine;

namespace Morgott.UI.Api
{
    // Feeds up to 4 strongest nearby point/spot lights (braziers, torches, teammate torches, Dverger circlets, wisplights)
    // per Morgott/Web Renderer via MaterialPropertyBlock at 10 Hz. Renderers are registered directly on material assignment
    // (zero scene scans) and Update disables itself whenever no web renderers are tracked. Global _MorgottWebLightCount
    // stays 0 so any untracked web mesh cleanly falls back to i.vlight.
    internal sealed class WebPointLights : MonoBehaviour
    {
        private const float UpdateInterval = 0.1f;

        private static readonly int LightCountId = Shader.PropertyToID("_MorgottWebLightCount");
        private static readonly int LightPosId = Shader.PropertyToID("_MorgottWebLightPos");
        private static readonly int LightColId = Shader.PropertyToID("_MorgottWebLightCol");
        private static readonly int LightDirId = Shader.PropertyToID("_MorgottWebLightDir");

        private static WebPointLights _instance;
        private static Shader _webShader;

        internal static Shader WebShader => _webShader;

        private readonly Vector4[] _pos = new Vector4[WebLightMath.MaxLights];
        private readonly Vector4[] _col = new Vector4[WebLightMath.MaxLights];
        private readonly Vector4[] _dir = new Vector4[WebLightMath.MaxLights];
        private readonly List<WebLightMath.Candidate> _candidates = new List<WebLightMath.Candidate>(64);
        private readonly WebLightMath.Candidate[] _top = new WebLightMath.Candidate[WebLightMath.MaxLights];
        private readonly List<Light> _scratchLights = new List<Light>(8);
        private readonly List<Material> _scratchMaterials = new List<Material>(4);
        private readonly List<Renderer> _renderers = new List<Renderer>(32);
        private readonly HashSet<Renderer> _rendererSet = new HashSet<Renderer>();
        private MaterialPropertyBlock _mpb;
        private float _nextUpdate;

        public static void Attach(GameObject host)
        {
            if (CoreApi.Headless || !host || _instance) return;
            _instance = host.AddComponent<WebPointLights>();
            _instance.enabled = false;
            ResetGlobals();
        }

        public static void SetShader(Shader webShader)
        {
            if (CoreApi.Headless || !webShader) return;
            _webShader = webShader;
        }

        internal static void Register(Renderer renderer)
        {
            if (!_instance || !renderer) return;
            if (_instance._rendererSet.Add(renderer))
                _instance._renderers.Add(renderer);
            if (!_instance.enabled)
            {
                _instance._nextUpdate = 0f;
                _instance.enabled = true;
            }
        }

        public static void ResetGlobals()
        {
            Shader.SetGlobalFloat(LightCountId, 0f);
        }

        private void OnDisable()
        {
            _renderers.Clear();
            _rendererSet.Clear();
            ResetGlobals();
        }

        private void OnDestroy()
        {
            _renderers.Clear();
            _rendererSet.Clear();
            ResetGlobals();
            if (_instance == this)
            {
                _instance = null;
                _webShader = null;
            }
        }

        private void Update()
        {
            if (!ZNetScene.instance)
            {
                enabled = false;
                return;
            }
            float now = Time.unscaledTime;
            if (now < _nextUpdate) return;
            _nextUpdate = now + UpdateInterval;

            var mpb = _mpb ?? (_mpb = new MaterialPropertyBlock());
            PruneRenderers(mpb);
            if (_renderers.Count == 0)
            {
                enabled = false;
                return;
            }

            if (!HasActiveRenderer()) return;

            GatherCandidates();

            for (int i = 0; i < _renderers.Count; i++)
            {
                var r = _renderers[i];
                if (!r || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                ApplyToRenderer(r, mpb);
            }
        }

        // Keeps disabled-but-alive web renderers (e.g. retracted BroodStrand LineRenderer) tracked;
        // prunes only destroyed renderers or renderers whose material switched away from _webShader.
        private void PruneRenderers(MaterialPropertyBlock mpb)
        {
            for (int i = _renderers.Count - 1; i >= 0; i--)
            {
                var r = _renderers[i];
                if (!r)
                {
                    _renderers.RemoveAt(i);
                    _rendererSet.Remove(r);
                    continue;
                }
                if (!UsesWebShader(r))
                {
                    if (r.HasPropertyBlock())
                    {
                        r.GetPropertyBlock(mpb);
                        mpb.SetFloat(LightCountId, 0f);
                        r.SetPropertyBlock(mpb);
                    }
                    _renderers.RemoveAt(i);
                    _rendererSet.Remove(r);
                }
            }
        }

        private bool UsesWebShader(Renderer r)
        {
            if (ReferenceEquals(_webShader, null)) return false;
            _scratchMaterials.Clear();
            r.GetSharedMaterials(_scratchMaterials);
            bool found = false;
            for (int i = 0; i < _scratchMaterials.Count; i++)
            {
                var mat = _scratchMaterials[i];
                if (mat && ReferenceEquals(mat.shader, _webShader))
                {
                    found = true;
                    break;
                }
            }
            _scratchMaterials.Clear();
            return found;
        }

        private bool HasActiveRenderer()
        {
            for (int i = 0; i < _renderers.Count; i++)
            {
                var r = _renderers[i];
                if (r && r.enabled && r.gameObject.activeInHierarchy) return true;
            }
            return false;
        }

        private void GatherCandidates()
        {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            _candidates.Clear();

            // World braziers, torches, campfires, cave lights.
            foreach (var lod in LightLod.m_lights)
            {
                if (lod && lod.m_light) TryAddLight(lod.m_light, linear);
            }

            // Local player + all loaded teammates (handheld torch, mist torch, Dverger circlet, attached lamps).
            var players = Player.GetAllPlayers();
            if (players != null)
            {
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    if (!p) continue;
                    _scratchLights.Clear();
                    p.GetComponentsInChildren(false, _scratchLights);
                    for (int j = 0; j < _scratchLights.Count; j++) TryAddLight(_scratchLights[j], linear);
                }
            }

            // Separate Demister objects (wisplight ball, wisp torches without LightLod).
            var demisters = Demister.GetDemisters();
            if (demisters != null)
            {
                for (int i = 0; i < demisters.Count; i++)
                {
                    var d = demisters[i];
                    if (!d) continue;
                    _scratchLights.Clear();
                    d.GetComponentsInChildren(false, _scratchLights);
                    for (int j = 0; j < _scratchLights.Count; j++) TryAddLight(_scratchLights[j], linear);
                }
            }
        }

        private void ApplyToRenderer(Renderer r, MaterialPropertyBlock mpb)
        {
            var b = r.bounds;
            var min = b.min;
            var max = b.max;
            int count = WebLightMath.SelectTop4ForBounds(_candidates, min.x, min.y, min.z, max.x, max.y, max.z, _top);

            r.GetPropertyBlock(mpb);
            mpb.SetFloat(LightCountId, count);
            if (count > 0)
            {
                for (int i = 0; i < count; i++)
                {
                    var l = _top[i];
                    _pos[i] = new Vector4(l.X, l.Y, l.Z, WebLightMath.InvRangeSq(l.Range));
                    _col[i] = new Vector4(l.R, l.G, l.B, l.CosOuter);
                    _dir[i] = new Vector4(l.DirX, l.DirY, l.DirZ, l.InvCosSpan);
                }
                for (int i = count; i < WebLightMath.MaxLights; i++)
                {
                    _pos[i] = Vector4.zero;
                    _col[i] = Vector4.zero;
                    _dir[i] = Vector4.zero;
                }
                mpb.SetVectorArray(LightPosId, _pos);
                mpb.SetVectorArray(LightColId, _col);
                mpb.SetVectorArray(LightDirId, _dir);
            }
            r.SetPropertyBlock(mpb);
        }

        private void TryAddLight(Light light, bool linear)
        {
            if (!light || (light.type != LightType.Point && light.type != LightType.Spot) || !light.enabled || !light.gameObject.activeInHierarchy)
                return;
            float intensity = light.intensity;
            float range = light.range;
            if (intensity <= WebLightMath.MinIntensity || range < WebLightMath.MinRange) return;

            var c = linear ? light.color.linear : light.color;
            var p = light.transform.position;
            if (light.type == LightType.Spot)
            {
                var fwd = light.transform.forward;
                float flen = fwd.magnitude;
                if (flen <= 1e-4f) return;
                fwd /= flen;

                float outerAngle = Mathf.Clamp(light.spotAngle, 0.5f, 179f);
                float outerRad = outerAngle * 0.5f * Mathf.Deg2Rad;
                float cosOuter = Mathf.Cos(outerRad);
                float innerAngle = (light.innerSpotAngle > 0f && light.innerSpotAngle < outerAngle)
                    ? light.innerSpotAngle
                    : outerAngle * 0.7f;
                float innerRad = innerAngle * 0.5f * Mathf.Deg2Rad;
                float cosInner = Mathf.Cos(innerRad);
                float invCosSpan = 1f / Mathf.Max(cosInner - cosOuter, 1e-4f);

                _candidates.Add(new WebLightMath.Candidate(
                    light.GetInstanceID(),
                    p.x, p.y, p.z,
                    range,
                    c.r * intensity, c.g * intensity, c.b * intensity,
                    fwd.x, fwd.y, fwd.z,
                    cosOuter, invCosSpan));
            }
            else
            {
                _candidates.Add(new WebLightMath.Candidate(
                    light.GetInstanceID(),
                    p.x, p.y, p.z,
                    range,
                    c.r * intensity, c.g * intensity, c.b * intensity));
            }
        }
    }

    // Tracks Morgott/Web renderers directly on material assignment (zero scene scans).
    [HarmonyPatch(typeof(Renderer))]
    internal static class WebPointLightsPatch
    {
        private static bool Prepare() => !CoreApi.Headless;

        [HarmonyPatch(nameof(Renderer.sharedMaterial), MethodType.Setter)]
        [HarmonyPostfix]
        private static void SetSharedMaterial_Postfix(Renderer __instance, Material value) => CheckMaterial(__instance, value);

        [HarmonyPatch(nameof(Renderer.material), MethodType.Setter)]
        [HarmonyPostfix]
        private static void SetMaterial_Postfix(Renderer __instance, Material value) => CheckMaterial(__instance, value);

        [HarmonyPatch(nameof(Renderer.sharedMaterials), MethodType.Setter)]
        [HarmonyPostfix]
        private static void SetSharedMaterials_Postfix(Renderer __instance, Material[] value) => CheckMaterials(__instance, value);

        [HarmonyPatch(nameof(Renderer.materials), MethodType.Setter)]
        [HarmonyPostfix]
        private static void SetMaterials_Postfix(Renderer __instance, Material[] value) => CheckMaterials(__instance, value);

        private static void CheckMaterial(Renderer renderer, Material value)
        {
            var shader = WebPointLights.WebShader;
            if (ReferenceEquals(shader, null) || !value) return;
            if (ReferenceEquals(value.shader, shader)) WebPointLights.Register(renderer);
        }

        private static void CheckMaterials(Renderer renderer, Material[] materials)
        {
            var shader = WebPointLights.WebShader;
            if (ReferenceEquals(shader, null) || materials == null) return;
            for (int i = 0; i < materials.Length; i++)
            {
                var mat = materials[i];
                if (mat && ReferenceEquals(mat.shader, shader))
                {
                    WebPointLights.Register(renderer);
                    return;
                }
            }
        }
    }
}
