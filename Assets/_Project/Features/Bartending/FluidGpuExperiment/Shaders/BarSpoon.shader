Shader "Slainte/FluidExperiment/BarSpoon"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        [HideInInspector] _MaskTex ("Mask", 2D) = "white" {}
        [HideInInspector] _NormalMap ("Normal", 2D) = "bump" {}
        [PerRendererData] _VesselSurface ("Vessel surface", 2D) = "black" {}
        [PerRendererData] _UseVesselSurface ("Inside vessel", Float) = 0
        _SubmergedOpacity ("Submerged opacity", Range(0,1)) = .55
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "CanUseSpriteAtlas"="True" }
        Pass
        {
            Tags { "LightMode"="Universal2D" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex SpoonVertex
            #pragma fragment SpoonFragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/ShapeLightShared.hlsl"

            struct Attributes
            {
                COMMON_2D_INPUTS
                half4 tint : COLOR;
            };
            struct Varyings
            {
                COMMON_2D_LIT_OUTPUTS
                half4 tint : COLOR;
                float2 vesselUV : TEXCOORD4;
            };
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Lit2DCommon.hlsl"

            TEXTURE2D(_VesselSurface); SAMPLER(sampler_VesselSurface);
            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float4x4 _WorldToLiquidQuad;
                float _UseVesselSurface, _SubmergedOpacity;
            CBUFFER_END

            Varyings SpoonVertex(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                SetUpSpriteInstanceProperties();
                input.positionOS = UnityFlipSprite(input.positionOS, unity_SpriteProps.xy);
                Varyings output = CommonLitVertex(input);
                output.tint = input.tint * unity_SpriteColor * _Color;
                // The display quad maps local [-1, 1] to the composited surface's [0, 1].
                float3 world = TransformObjectToWorld(input.positionOS);
                output.vesselUV = mul(_WorldToLiquidQuad, float4(world, 1)).xy * .5 + .5;
                return output;
            }

            half4 SpoonFragment(Varyings input) : SV_Target
            {
                half4 tint = input.tint;
                if (_UseVesselSurface > .5)
                {
                    // The surface has zero alpha in air and ingredient-dependent alpha in liquid.
                    float a = SAMPLE_TEXTURE2D(_VesselSurface, sampler_VesselSurface, input.vesselUV).a;
                    tint.a *= lerp(1, _SubmergedOpacity, smoothstep(.001, .06, a));
                }
                return CommonLitFragment(input, tint);
            }
            ENDHLSL
        }
    }
}
