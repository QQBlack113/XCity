Shader "XCity/Glow"
{
    // Night light pools under street lamps: additive, strength = vertex alpha x _XCityNight (0 by day).
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        ZWrite Off
        Blend One One
        Cull Off
        Offset -1, -1
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float _XCityNight;
            struct appdata { float4 vertex : POSITION; fixed4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; fixed4 color : COLOR; };
            v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.color = v.color; return o; }
            fixed4 frag(v2f i) : SV_Target
            {
                float k = i.color.a * i.color.a * saturate(_XCityNight) * 0.55;
                return fixed4(i.color.rgb * k, 1);
            }
            ENDCG
        }
    }
}
