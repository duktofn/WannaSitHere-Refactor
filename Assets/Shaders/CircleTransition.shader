Shader "Custom/CircleTransition"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Color", Color) = (0, 0, 0, 1)
        _Radius ("Circle Radius", Range(0.0, 1.5)) = 0
        _CenterX ("Center X", Range(0.0, 1.0)) = 0.5
        _CenterY ("Center Y", Range(0.0, 1.0)) = 0.5
        _Smoothness ("Edge Smoothness", Range(0.0001, 0.05)) = 0.002
        _TransitionType ("Transition Type", Int) = 0
        _Progress ("Normalized Progress", Range(0.0, 1.0)) = 0
        _ScreenBounds ("Visible Screen UV Bounds", Vector) = (0, 0, 1, 1)
        _BlindCount ("Blind Strip Count", Range(2, 16)) = 6
    }
    SubShader
    {
        Tags
        {
            "RenderType"="Transparent"
            "Queue"="Transparent"
        }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag

            #include "UnityCG.cginc"

            sampler2D _MainTex;
            fixed4 _Color;
            float _Radius;
            float _CenterX;
            float _CenterY;
            float _Smoothness;
            float _TransitionType;
            float _Progress;
            float4 _ScreenBounds;
            float _BlindCount;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float2 uv : TEXCOORD0;
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color;
                return o;
            }

            // Signed distance to a 5-pointed star (negative inside, positive outside)
            float sdStar5(float2 p, float r, float rf)
            {
                const float2 k1 = float2(0.809016994375, -0.587785252292);
                const float2 k2 = float2(-k1.x, k1.y);
                p.x = abs(p.x);
                p -= 2.0 * max(dot(k1, p), 0.0) * k1;
                p -= 2.0 * max(dot(k2, p), 0.0) * k2;
                p.x = abs(p.x);
                p.y -= r;
                float2 ba = rf * float2(-k1.y, k1.x) - float2(0.0, 1.0);
                float h = clamp(dot(p, ba) / dot(ba, ba), 0.0, r);
                return length(p - ba * h) * sign(p.y * ba.x - p.x * ba.y);
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 center = float2(_CenterX, _CenterY);
                int transitionType = (int)round(_TransitionType);

                // Style 0: Classic Iris Circle (100% backward-compatible with _Radius)
                if (transitionType == 0)
                {
                    if (_Radius <= 0.00001)
                    {
                        return i.color;
                    }

                    float dist = distance(i.uv, center);
                    float aa = max(_Smoothness, fwidth(dist) * 1.25);
                    float innerAlpha = 1.0 - smoothstep(max(0.0, _Radius - aa), _Radius, dist);
                    return fixed4(i.color.rgb, i.color.a * (1.0 - innerAlpha));
                }

                // Normalized progress styles (0 = fully covered, 1 = fully revealed)
                float p = saturate(_Progress);
                if (p <= 0.00001)
                {
                    return i.color;
                }
                if (p >= 0.99999)
                {
                    return fixed4(i.color.rgb, 0.0);
                }

                float2 cMin = _ScreenBounds.xy;
                float2 cMax = _ScreenBounds.zw;
                float2 boundsSize = max(cMax - cMin, float2(0.0001, 0.0001));
                float2 screenUV = (i.uv - cMin) / boundsSize;
                float2 maxDelta = max(abs(center - cMin), abs(cMax - center));

                float innerAlpha = 0.0;

                if (transitionType == 1)
                {
                    // Style 1: Diamond Wipe (true 1:1 diamond in square UV space)
                    float2 d = abs(i.uv - center);
                    float dist = d.x + d.y;
                    float maxDist = maxDelta.x + maxDelta.y;
                    float aa = max(_Smoothness, fwidth(dist) * 1.25);
                    float threshold = p * (maxDist + aa * 2.0);
                    innerAlpha = 1.0 - smoothstep(max(0.0, threshold - aa), threshold, dist);
                }
                else if (transitionType == 2)
                {
                    // Style 2: Diagonal Sweep (true 45-degree sweep from top-left to bottom-right)
                    float2 topLeft = float2(cMin.x, cMax.y);
                    float2 dir = float2(0.70710678, -0.70710678);
                    float maxProj = (boundsSize.x + boundsSize.y) * 0.70710678;
                    float metric = dot(i.uv - topLeft, dir) / max(maxProj, 0.0001);
                    float aa = max(_Smoothness * 2.0, fwidth(metric) * 1.5);
                    float threshold = p * (1.0 + aa * 2.0) - aa;
                    innerAlpha = 1.0 - smoothstep(threshold, threshold + aa, metric);
                }
                else if (transitionType == 3)
                {
                    // Style 3: Horizontal Curtain (parting horizontally from screen center)
                    float dist = abs(screenUV.x - 0.5) * 2.0;
                    float aa = max(_Smoothness * 2.0, fwidth(dist) * 1.5);
                    float threshold = p * (1.0 + aa * 2.0);
                    innerAlpha = 1.0 - smoothstep(max(0.0, threshold - aa), threshold, dist);
                }
                else if (transitionType == 4)
                {
                    // Style 4: Vertical Blinds (staggered crisp vertical strips across screen)
                    float count = max(_BlindCount, 2.0);
                    float scaledX = screenUV.x * count;
                    float stripIndex = floor(clamp(scaledX, 0.0, count - 0.0001));
                    float localX = frac(scaledX);
                    float stripDist = abs(localX - 0.5) * 2.0;

                    float stagger = 0.25;
                    float stripDelay = (stripIndex / max(count - 1.0, 1.0)) * stagger;
                    float localP = saturate((p - stripDelay) / (1.0 - stagger));

                    float aa = max(_Smoothness * count, fwidth(stripDist) * 1.5);
                    float threshold = localP * (1.0 + aa * 2.0);
                    innerAlpha = 1.0 - smoothstep(max(0.0, threshold - aa), threshold, stripDist);
                }
                else if (transitionType == 5)
                {
                    // Style 5: Star Wipe (cozy 5-pointed star iris with gentle rotation)
                    float2 rel = i.uv - center;
                    float angle = (1.0 - p) * 0.35;
                    float s = sin(angle);
                    float c = cos(angle);
                    rel = float2(rel.x * c - rel.y * s, rel.x * s + rel.y * c);

                    float maxR = (length(maxDelta) / 0.45) + 0.02;
                    float r = p * maxR;
                    float sdf = sdStar5(rel, r, 0.52);
                    float aa = max(_Smoothness, fwidth(sdf) * 1.25);
                    innerAlpha = 1.0 - smoothstep(-aa, aa, sdf);
                }
                else
                {
                    // Style 6: Radial Clock (360-degree clockwise sweep from 12 o'clock)
                    float2 rel = i.uv - center;
                    float angle01 = (dot(rel, rel) < 1e-10) ? 0.0 : frac(atan2(rel.x, rel.y) / 6.28318530718);
                    float aa = max(_Smoothness * 2.0, 0.008);
                    float threshold = p * (1.0 + aa * 2.0) - aa;
                    innerAlpha = 1.0 - smoothstep(threshold, threshold + aa, angle01);
                }

                return fixed4(i.color.rgb, i.color.a * (1.0 - innerAlpha));
            }
            ENDCG
        }
    }
}