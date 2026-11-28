using System;
using System.IO;
using Morgott.Core;
using Morgott.UI.Api;
using Xunit;

namespace Morgott.UI.Tests
{
    // Morgott/Web property names are the Core IVfx.Web contract (consumer: Morgott.Creatures spider webs).
    public class WebShaderTests
    {
        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "art", "vfx", "Web.shader"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return dir.FullName;
        }

        private static string Shader() => File.ReadAllText(Path.Combine(RepoRoot(), "art", "vfx", "Web.shader"));

        private static readonly string[] Props =
        {
            "_Mode", "_MainTex", "_Color", "_Opacity", "_DewColor", "_DewDensity", "_DewSparkle", "_Rime", "_Glow", "_WindAmp",
            "_WindFreq", "_FadeNear", "_FadeFar", "_Tear", "_TriScale", "_BurnStart", "_Clock", "_SweepSpeed", "_BurnEdge",
            "_BurnColor", "_CharColor", "_BurnOrigin", "_WebTex", "_WrapTex", "_WebGain",
        };

        [Fact]
        public void DeclaresEveryContractProperty()
        {
            var s = Shader();
            foreach (var name in Props) Assert.Contains($"        {name} (\"", s);
        }

        // Creatures meshes: UV0 = (u, v, tile, card edge); tile 4 = direct UVs into the vanilla web atlas (VfxProvider binds _WebTex).
        [Fact]
        public void VanillaTileAndCardEdge()
        {
            var s = Shader();
            Assert.Contains("float4 uv : TEXCOORD0;", s);
            Assert.Contains("i.uv.z > 3.5 ? saturate(tex2D(_WebTex, saturate(i.uv.xy)).a * _WebGain)", s);
        }

        [Fact]
        public void SheetArrayMatchesCore() => Assert.Contains($"float4 _SheetState[{WebBurn.MaxSheets}];", Shader());

        [Fact]
        public void OffSentinelMatchesCore()
        {
            Assert.Contains($"Float) = {WebBurn.Off.ToString("0", System.Globalization.CultureInfo.InvariantCulture)}", Shader());
            Assert.Contains($"_BurnStart > {(WebBurn.Off / 2f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}", Shader());
        }

        // GoneAt == shader clip: the noise threshold stays below progress 1 (cutAt = 0.1 + 0.8 * n, n in 0..1).
        [Fact]
        public void BurnThresholdBelowOne() => Assert.Contains("float cutAt = 0.1 + 0.8 * n;", Shader());

        [Fact]
        public void DefaultsMatchCore()
        {
            var s = Shader();
            Assert.Contains($"_SweepSpeed (\"Sweep speed (m/s)\", Float) = {WebBurn.DefaultSweepSpeed}", s);
            Assert.Contains($"_BurnEdge (\"Burn window (s)\", Float) = {WebBurn.DefaultEdge.ToString(System.Globalization.CultureInfo.InvariantCulture)}", s);
        }

        // Single-pass ForwardBase (no additive ForwardAdd over-brightening on stacked sheets), NaN-safe in interiors,
        // two-sided vertex light sum, and single-pass local point lights.
        [Fact]
        public void InteriorSafeAndSinglePassPointLit()
        {
            var s = Shader();
            Assert.DoesNotContain("ForwardAdd", s);
            Assert.DoesNotContain("normalize(", s);
            Assert.DoesNotContain("UnityObjectToWorldNormal(", s);
            Assert.Contains("SafeNormalize(", s);
            Assert.Contains("VERTEXLIGHT_ON", s);
            Assert.Contains("Shade4PointLights(", s);
            Assert.Contains("vlPos + vlNeg", s);
            Assert.Contains("_MorgottWebLightPos", s);
            Assert.Contains("_MorgottWebLightDir", s);
        }

        // Unity asset-bundle builds without scenes strip all fog variants when m_FogStripping is 0 (Automatic).
        [Fact]
        public void UnityGraphicsSettingsKeepsAllFogVariants()
        {
            var gs = File.ReadAllText(Path.Combine(RepoRoot(), "unity", "ProjectSettings", "GraphicsSettings.asset"));
            Assert.Contains("m_FogStripping: 1", gs);
            Assert.Contains("m_FogKeepLinear: 1", gs);
            Assert.Contains("m_FogKeepExp: 1", gs);
            Assert.Contains("m_FogKeepExp2: 1", gs);
        }

        [Fact]
        public void SelectTop4ForBounds_RanksDeduplicatesCullsAndCapsAtFour()
        {
            var candidates = new[]
            {
                new WebLightMath.Candidate(1, 0f, 0f, 1f, 10f, 1.5f, 1.0f, 0.5f),   // close torch (rank 1)
                new WebLightMath.Candidate(1, 0f, 0f, 1f, 10f, 1.5f, 1.0f, 0.5f),   // duplicate id -> skipped
                new WebLightMath.Candidate(2, 5f, 0f, 0f, 14f, 2.0f, 1.0f, 0.2f),   // nearby brazier (rank 2)
                new WebLightMath.Candidate(3, 8f, 0f, 0f, 12f, 0.2f, 0.4f, 1.2f),   // wisplight (rank 3)
                new WebLightMath.Candidate(4, 9f, 0f, 0f, 12f, 1.0f, 0.8f, 0.6f),   // mid torch (rank 4)
                new WebLightMath.Candidate(5, 11f, 0f, 0f, 12f, 0.8f, 0.6f, 0.4f),  // weaker 5th -> dropped by cap
                new WebLightMath.Candidate(6, 20f, 0f, 0f, 10f, 5.0f, 5.0f, 5.0f),  // out of range of bounds -> culled
                new WebLightMath.Candidate(7, 0f, 0f, 0f, 0.1f, 3.0f, 3.0f, 3.0f),  // below MinRange -> culled
                new WebLightMath.Candidate(8, 0f, 0f, 0f, 10f, 0.005f, 0f, 0f),     // below MinIntensity -> culled
                new WebLightMath.Candidate(9, float.NaN, 0f, 0f, 10f, 2f, 2f, 2f),  // NaN -> culled
            };
            var output = new WebLightMath.Candidate[WebLightMath.MaxLights];

            int count = WebLightMath.SelectTop4ForBounds(candidates, -1f, -1f, -1f, 1f, 1f, 1f, output);

            Assert.Equal(4, count);
            Assert.Equal(1, output[0].Id);
            Assert.Equal(2, output[1].Id);
            Assert.Equal(3, output[2].Id);
            Assert.Equal(4, output[3].Id);
        }

        [Fact]
        public void SelectTop4ForBounds_HandlesEmptyAndZeroIdWithoutFalseDedup()
        {
            var output = new WebLightMath.Candidate[WebLightMath.MaxLights];
            Assert.Equal(0, WebLightMath.SelectTop4ForBounds(Array.Empty<WebLightMath.Candidate>(), -1f, -1f, -1f, 1f, 1f, 1f, output));

            var zeroIds = new[]
            {
                new WebLightMath.Candidate(0, 1f, 0f, 0f, 8f, 1f, 1f, 1f),
                new WebLightMath.Candidate(0, 2f, 0f, 0f, 8f, 1f, 1f, 1f),
            };
            Assert.Equal(2, WebLightMath.SelectTop4ForBounds(zeroIds, -1f, -1f, -1f, 1f, 1f, 1f, output));
        }

        [Fact]
        public void SelectTop4ForBounds_StationaryWebKeepsNearbyLampDespiteDistantBrightLamps()
        {
            // Stationary web at origin with one local lamp (id 10); 4 much brighter lamps sit 12 m away near the player.
            var candidates = new[]
            {
                new WebLightMath.Candidate(10, 2f, 0f, 0f, 8f, 1.0f, 0.8f, 0.4f),
                new WebLightMath.Candidate(21, 12f, 0f, 0f, 6f, 5.0f, 5.0f, 5.0f),
                new WebLightMath.Candidate(22, 12f, 1f, 0f, 6f, 5.0f, 5.0f, 5.0f),
                new WebLightMath.Candidate(23, 12f, 0f, 1f, 6f, 5.0f, 5.0f, 5.0f),
                new WebLightMath.Candidate(24, 12f, 0f, -1f, 6f, 5.0f, 5.0f, 5.0f),
            };
            var output = new WebLightMath.Candidate[WebLightMath.MaxLights];

            int count = WebLightMath.SelectTop4ForBounds(candidates, -1f, -1f, -1f, 1f, 1f, 1f, output);

            Assert.Equal(1, count);
            Assert.Equal(10, output[0].Id);
        }

        [Fact]
        public void SelectTop4ForBounds_SpotLightAimedAtBoundsSelectedAndAimedAwayRejected()
        {
            float cosOuter = (float)Math.Cos(30.0 * Math.PI / 180.0);
            float cosInner = (float)Math.Cos(21.0 * Math.PI / 180.0);
            float invCosSpan = 1f / (cosInner - cosOuter);

            // Web AABB sits at z = 4..6; both spot lights sit at origin (range 12).
            var candidates = new[]
            {
                new WebLightMath.Candidate(1, 0f, 0f, 0f, 12f, 3f, 3f, 3f, 0f, 0f, -1f, cosOuter, invCosSpan), // aimed away (-Z) -> rejected
                new WebLightMath.Candidate(2, 0f, 0f, 0f, 12f, 2f, 2f, 2f, 0f, 0f, 1f, cosOuter, invCosSpan),  // aimed at web (+Z) -> selected
            };
            var output = new WebLightMath.Candidate[WebLightMath.MaxLights];

            int count = WebLightMath.SelectTop4ForBounds(candidates, -1f, -1f, 4f, 1f, 1f, 6f, output);

            Assert.Equal(1, count);
            Assert.Equal(2, output[0].Id);
        }

        [Fact]
        public void SelectTop4ForBounds_SpotLightOverLargeCarpetAndGrazingCorner()
        {
            float cosOuter = (float)Math.Cos(30.0 * Math.PI / 180.0);
            float cosInner = (float)Math.Cos(21.0 * Math.PI / 180.0);
            float invCosSpan = 1f / (cosInner - cosOuter);
            float diag = (float)(1.0 / Math.Sqrt(2.0));

            // 16x16 m spider-web carpet: [-8, 0, -8] .. [8, 0.2, 8], bounding sphere center (0, 0.1, 0), R ~= 11.314 m.
            // 1) HelmetDverger at (0, 1.8, 0) rotated 45 deg sideways over carpet center (apex inside bounding sphere) -> selected.
            var overCenter = new[]
            {
                new WebLightMath.Candidate(11, 0f, 1.8f, 0f, 20f, 2f, 2f, 2f, diag, 0f, diag, cosOuter, invCosSpan),
            };
            var output = new WebLightMath.Candidate[WebLightMath.MaxLights];
            Assert.Equal(1, WebLightMath.SelectTop4ForBounds(overCenter, -8f, 0f, -8f, 8f, 0.2f, 8f, output));
            Assert.Equal(11, output[0].Id);

            // 2) Spot light placed outside bounding sphere (-12, 1.8, 0) aiming across corner (-7, 0.1, 7) -> selected;
            //    spot light at same position behind apex aiming away (-X) -> rejected.
            float gx = 5f, gy = -1.7f, gz = 7f;
            float glen = (float)Math.Sqrt(gx * gx + gy * gy + gz * gz);
            var outsideSphere = new[]
            {
                new WebLightMath.Candidate(12, -12f, 1.8f, 0f, 20f, 3f, 3f, 3f, -1f, 0f, 0f, cosOuter, invCosSpan),
                new WebLightMath.Candidate(13, -12f, 1.8f, 0f, 20f, 2f, 2f, 2f, gx / glen, gy / glen, gz / glen, cosOuter, invCosSpan),
            };
            Assert.Equal(1, WebLightMath.SelectTop4ForBounds(outsideSphere, -8f, 0f, -8f, 8f, 0.2f, 8f, output));
            Assert.Equal(13, output[0].Id);
        }

        [Fact]
        public void WebPointLights_NeverScansSceneWithFindObjects()
        {
            var src = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Morgott.UI", "Api", "WebPointLights.cs"));
            Assert.DoesNotContain("FindObjectsByType", src);
            Assert.DoesNotContain("FindObjectsOfType", src);
        }

        [Fact]
        public void SelectTop4ForBounds_OutOfRangeLightsReturnZeroToPreserveVertexLightFallback()
        {
            var candidates = new[]
            {
                new WebLightMath.Candidate(1, 20f, 0f, 0f, 10f, 3f, 3f, 3f),
                new WebLightMath.Candidate(2, -15f, 0f, 0f, 8f, 4f, 4f, 4f),
            };
            var output = new WebLightMath.Candidate[WebLightMath.MaxLights];

            int count = WebLightMath.SelectTop4ForBounds(candidates, -1f, -1f, -1f, 1f, 1f, 1f, output);

            Assert.Equal(0, count);
        }
    }
}
