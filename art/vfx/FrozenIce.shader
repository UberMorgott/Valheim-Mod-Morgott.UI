// Morgott.Core ISnowVfx.FrozenIce(): opaque BlinnPhong surface shader for seamless anti-tiling near+distant frozen
// water (world-XZ warped multi-scale sampling, wind-swept snow drifts, deep-ice leads, uncompressed RGB PNG normal
// unpacking, and linear SH ambient so the Gamma-built unity/ bundle matches Linear Valheim without ambient washout).
Shader "Morgott/FrozenIce"
{
    Properties
    {
        _MainTex ("Ice Albedo", 2D) = "white" {}
        _BumpMap ("Ice Normal (RGB PNG)", 2D) = "bump" {}
        _BumpScale ("Normal Scale", Range(0, 2.5)) = 1.15
        _Color ("Bare Ice Tint", Color) = (0.64, 0.76, 0.86, 1)
        _DeepIceColor ("Clear Deep Ice Tint", Color) = (0.45, 0.58, 0.71, 1)
        _SnowDriftColor ("Snow Drift Color", Color) = (0.79, 0.83, 0.89, 1)
        _SpecColor ("Specular Color", Color) = (0.38, 0.46, 0.54, 1)
        _Shininess ("Ice Shininess", Range(0.03, 1)) = 0.45
        _Glossiness ("Bare Ice Specular Strength", Range(0, 1)) = 0.62
        _SnowGloss ("Snow Drift Specular Strength", Range(0, 1)) = 0.10
        _DetailScale ("Near Detail Scale", Float) = 0.135
        _MidScale ("Mid Breakup Scale", Float) = 0.047
        _FarScale ("Far Macro Scale", Float) = 0.017
    }
    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "IgnoreProjector" = "True" }

        CGPROGRAM
        #pragma surface surf BlinnPhong vertex:vert fullforwardshadows noambient nolightmap nodynlightmap nodirlightmap nometa noinstancing
        #pragma target 3.0

        sampler2D _MainTex, _BumpMap;
        fixed4 _Color, _DeepIceColor, _SnowDriftColor;
        half _BumpScale, _Shininess, _Glossiness, _SnowGloss;
        float _DetailScale, _MidScale, _FarScale;

        struct Input
        {
            float2 uv_MainTex;
            float3 worldPos;
            float3 worldNormal;
            float3 shL2;
            half isTop;
            INTERNAL_DATA
        };

        float Hash(float2 p)
        {
            p = frac(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return frac(p.x * p.y);
        }

        float Noise(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            return lerp(
                lerp(Hash(i), Hash(i + float2(1.0, 0.0)), f.x),
                lerp(Hash(i + float2(0.0, 1.0)), Hash(i + float2(1.0, 1.0)), f.x),
                f.y);
        }

        // Runtime-loaded RGBA32 PNG normals (not DXT5nm), so unpack RGB channels directly.
        float3 UnpackRgbNormal(float4 t, float scale)
        {
            float3 n = t.xyz * 2.0 - 1.0;
            n.xy *= scale;
            return normalize(n);
        }

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            float3 wn = UnityObjectToWorldNormal(v.normal + float3(0, 1e-4, 0));
            o.shL2 = SHEvalLinearL2(half4(wn, 1));
            o.isTop = step(0.5, abs(wn.y));
        }

        void surf(Input IN, inout SurfaceOutput o)
        {
            if (IN.isTop > 0.5)
            {
                float2 xz = IN.worldPos.xz;
                float2 warp = (float2(Noise(xz * 0.055), Noise(xz * 0.055 + 19.7)) - 0.5) * 1.8;

                // 37 deg and 113 deg rotations break periodic grid alignment across near/mid/far taps.
                float2x2 rot37 = float2x2(0.7986355, -0.6018150, 0.6018150, 0.7986355);
                float2x2 rotNeg37 = float2x2(0.7986355, 0.6018150, -0.6018150, 0.7986355);
                float2x2 rot113 = float2x2(-0.3907311, -0.9205049, 0.9205049, -0.3907311);

                float2 uvA = (xz + warp * 0.35) * _DetailScale;
                float2 uvB = mul(rot37, xz + warp) * _MidScale;
                float2 uvC = mul(rot113, xz) * _FarScale;

                float blendAB = smoothstep(0.25, 0.75, Noise(xz * 0.05 + 4.1));
                float blendBC = smoothstep(0.2, 0.8, Noise(xz * 0.018 + 11.3));
                float farT = smoothstep(35.0, 220.0, length(IN.worldPos - _WorldSpaceCameraPos));

                float3 texA = tex2D(_MainTex, uvA).rgb;
                float3 texB = tex2D(_MainTex, uvB).rgb;
                float3 texC = tex2D(_MainTex, uvC).rgb;

                float3 albedoNear = lerp(texA, texB, blendAB * 0.65);
                float3 albedoFar = lerp(texB, texC, blendBC * 0.70);
                float3 iceTex = lerp(albedoNear, albedoFar, farT);

                float2 wxz = float2(dot(xz, float2(0.84, 0.54)), dot(xz, float2(-0.54, 0.84))) * float2(0.014, 0.032);
                float driftNoise = Noise(wxz) * 0.60 + Noise(wxz * 2.4 + 7.1) * 0.40;
                float snowDrift = smoothstep(0.46, 0.76, driftNoise);
                float deepIce = smoothstep(0.28, 0.72, Noise(xz * 0.009 + 31.4));

                float3 baseIce = lerp(_DeepIceColor.rgb, _Color.rgb, deepIce) * iceTex;
                o.Albedo = lerp(baseIce, _SnowDriftColor.rgb * lerp(0.92, 1.04, iceTex.g), snowDrift * 0.78);

                float3 nA = UnpackRgbNormal(tex2D(_BumpMap, uvA), _BumpScale * (1.0 - 0.75 * farT));
                float3 nB = UnpackRgbNormal(tex2D(_BumpMap, uvB), _BumpScale * 0.65);
                nB.xy = mul(rotNeg37, nB.xy);
                float3 nIce = lerp(nA, nB, blendAB * 0.65);
                nIce.xy *= lerp(1.0, 0.30, snowDrift);
                o.Normal = normalize(nIce);

                o.Specular = lerp(_Shininess, 0.14, snowDrift);
                o.Gloss = lerp(_Glossiness, _SnowGloss, snowDrift);
            }
            else
            {
                o.Albedo = tex2D(_MainTex, IN.uv_MainTex).rgb * _Color.rgb * 0.88;
                o.Normal = UnpackRgbNormal(tex2D(_BumpMap, IN.uv_MainTex), _BumpScale);
                o.Specular = _Shininess;
                o.Gloss = _Glossiness * 0.7;
            }

            half4 n = half4(normalize(WorldNormalVector(IN, o.Normal)), 1);
            o.Emission = o.Albedo * max(0, SHEvalLinearL0L1(n) + IN.shL2);
            o.Alpha = 1;
        }
        ENDCG
    }
    FallBack Off
}
