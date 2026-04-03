#ifndef MAX_LIGHTS
#define MAX_LIGHTS 32
#endif

struct VSIn
{
    float3 Position : POSITION;
    float3 Normal   : NORMAL;
    float2 TexCoord : TEXCOORD0;
};

struct VSOut
{
    float4 PositionCS : SV_Position;
    float3 FragPosWS : TEXCOORD0;
    float3 NormalWS  : TEXCOORD1;
    float2 TexCoord  : TEXCOORD2;
    float4 FragPosLightSpace0 : TEXCOORD3;
    float4 FragPosLightSpace1 : TEXCOORD4;
    float4 FragPosLightSpace2 : TEXCOORD5;
    float4 FragPosLightSpace3 : TEXCOORD6;
    float FragDepthVS : TEXCOORD7;
};

cbuffer PerObject : register(b0)
{
    float4x4 uMVP;
    float4x4 uModel;
    float4x4 uView;
    float4x4 uLightSpaceMatrix0;
    float4x4 uLightSpaceMatrix1;
    float4x4 uLightSpaceMatrix2;
    float4x4 uLightSpaceMatrix3;
};

cbuffer MaterialParams : register(b1)
{
    float4 uColor;
    float2 uUVScale;
    float2 uUVOffset;
    float  uMetallic;
    float  uSpecular;
    float  uRoughness;
    float  _padMat0;
    float4 uEmission;
    uint   uUseTexture;
    uint   uUseNormalMap;
    uint   uUseSpecularMap;
    uint   _padMat1;
};

cbuffer LightingParams : register(b2)
{
    int   uLightCount;
    int   uShadowLightIndex;
    int   _padLight0;
    int   _padLight1;
    int   uLightTypes[MAX_LIGHTS];
    float3 uLightDirections[MAX_LIGHTS];
    float  _padLD[MAX_LIGHTS];
    float3 uLightPositions[MAX_LIGHTS];
    float  _padLP[MAX_LIGHTS];
    float3 uLightColors[MAX_LIGHTS];
    float  _padLC[MAX_LIGHTS];
    float  uLightRanges[MAX_LIGHTS];
    float  uSpotCosAngles[MAX_LIGHTS];
    float  _padL2[MAX_LIGHTS];
    float  _padL3[MAX_LIGHTS];
};

cbuffer ShadowParams : register(b3)
{
    float uVSMMinVariance;
    float uVSMLeakReduction;
    float uShadowOpacity;
    float uCascadeBlendArea;
    int uUseShadows;
    int uUseCascadedShadows;
    int uCascadeCount;
    int uSoftShadows;
    int uShadowQuality;
    float uCascadeDepth0;
    float uCascadeDepth1;
    float uCascadeDepth2;
    float uCascadeDepth3;
    int uUseVSM;
    float uOldShadowBias;
    float uOldNormalBias;
    float _padShadow;
};

Texture2D uTexture : register(t0);
SamplerState uTextureSampler : register(s0);
Texture2D uNormalMap : register(t8);
SamplerState uNormalSampler : register(s8);
Texture2D uSpecularMap : register(t9);
SamplerState uSpecularSampler : register(s9);
Texture2D uShadowMap0 : register(t1);
Texture2D uShadowMap1 : register(t2);
Texture2D uShadowMap2 : register(t3);
Texture2D uShadowMap3 : register(t4);
SamplerState uShadowSampler : register(s1);

static const float2 kPoissonDisk32[32] =
{
    float2(-0.613392,  0.617481), float2( 0.170019, -0.040254),
    float2(-0.299417,  0.791925), float2( 0.645680,  0.493210),
    float2(-0.651784,  0.717887), float2( 0.421003,  0.027070),
    float2(-0.817194, -0.271096), float2(-0.705374, -0.668203),
    float2( 0.977050, -0.108615), float2( 0.063326,  0.142369),
    float2( 0.203528,  0.214331), float2(-0.667531,  0.326090),
    float2(-0.098422, -0.295755), float2(-0.885922,  0.215369),
    float2( 0.566637,  0.605213), float2( 0.039766, -0.396100),
    float2( 0.308546, -0.891201), float2(-0.093909, -0.890445),
    float2( 0.111921, -0.888637), float2( 0.508736, -0.578866),
    float2(-0.428035,  0.494363), float2( 0.139783,  0.660326),
    float2(-0.492372, -0.458685), float2( 0.827699,  0.117278),
    float2(-0.139264,  0.320192), float2(-0.324772, -0.698413),
    float2( 0.698413,  0.324772), float2(-0.698413,  0.324772),
    float2( 0.324772,  0.698413), float2(-0.324772,  0.698413),
    float2( 0.698413, -0.324772), float2( 0.324772, -0.698413)
};

static float Hash12(float2 p)
{
    float h = sin(dot(p, float2(12.9898, 78.233))) * 43758.5453;
    return frac(h);
}

static float smootherstep(float edge0, float edge1, float x)
{
    float t = saturate((x - edge0) / (edge1 - edge0));
    return t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
}

static float EVSMShadow(float2 uv, float depth, float leakReduction)
{
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return 1.0;
    
    float2 moments = uShadowMap0.SampleLevel(uShadowSampler, uv, 0);
    float m1 = moments.r;
    float m2 = moments.g;
    
    float expFactor = 10.0;
    float depthScaled = depth * expFactor;
    
    float p_upper = 0.0;
    if (depthScaled <= log(max(m1, 1e-6)))
        p_upper = 1.0;
    else
    {
        float mean = log(max(m1, 1e-6));
        float diff = depthScaled - mean;
        p_upper = exp(-diff);
    }
    
    float p_lower = 0.0;
    if (depthScaled >= -log(max(m2, 1e-6)))
        p_lower = 1.0;
    else
    {
        float mean = -log(max(m2, 1e-6));
        float diff = mean - depthScaled;
        p_lower = exp(-diff);
    }
    
    float p_max = min(p_upper, p_lower);
    return saturate(lerp(leakReduction, 1.0, p_max));
}

static float EVSMShadowPCF(Texture2D shadowMap, float2 uv, float depth, float leakReduction, float texelSize)
{
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return 1.0;
    
    float shadowSum = 0.0;
    float totalWeight = 0.0;
    
    float filterRadius;
    int sampleCount;
    
    if (uShadowQuality == 0) { filterRadius = texelSize * 4.0; sampleCount = 9; }
    else if (uShadowQuality == 1) { filterRadius = texelSize * 5.0; sampleCount = 16; }
    else if (uShadowQuality == 2) { filterRadius = texelSize * 6.0; sampleCount = 25; }
    else if (uShadowQuality == 3) { filterRadius = texelSize * 7.0; sampleCount = 32; }
    else { filterRadius = texelSize * 9.0; sampleCount = 32; }
    
    float angle = Hash12(uv) * 6.28318;
    float s = sin(angle);
    float c = cos(angle);
    float2x2 rot = float2x2(c, -s, s, c);
    
    float2 centerMoments = shadowMap.SampleLevel(uShadowSampler, uv, 0);
    float centerDepth = log(max(centerMoments.r, 1e-6)) / 10.0;
    
    [unroll]
    for (int i = 0; i < 32; i++)
    {
        if (i >= sampleCount) break;
        
        float2 offset = mul(rot, kPoissonDisk32[i]);
        float dist = length(offset);
        if (dist > 1.0) continue;
        
        float2 sampleUV = uv + offset * filterRadius;
        
        if (sampleUV.x >= 0.0 && sampleUV.x <= 1.0 && sampleUV.y >= 0.0 && sampleUV.y <= 1.0)
        {
            float2 moments = shadowMap.SampleLevel(uShadowSampler, sampleUV, 0);
            float m1 = moments.r;
            float m2 = moments.g;
            
            float expFactor = 10.0;
            float depthScaled = depth * expFactor;
            
            float p_upper = 0.0;
            if (depthScaled <= log(max(m1, 1e-6)))
                p_upper = 1.0;
            else
            {
                float mean = log(max(m1, 1e-6));
                float diff = depthScaled - mean;
                p_upper = exp(-diff);
            }
            
            float p_lower = 0.0;
            if (depthScaled >= -log(max(m2, 1e-6)))
                p_lower = 1.0;
            else
            {
                float mean = -log(max(m2, 1e-6));
                float diff = mean - depthScaled;
                p_lower = exp(-diff);
            }
            
            float p_max = min(p_upper, p_lower);
            float sampleShadow = saturate(lerp(leakReduction, 1.0, p_max));
            
            float spatialWeight = exp(-dist * 3.0);
            float sampleDepth = log(max(m1, 1e-6)) / 10.0;
            float depthDiff = abs(sampleDepth - centerDepth);
            float depthWeight = exp(-depthDiff * 50.0);
            float weight = spatialWeight * depthWeight;
            
            shadowSum += sampleShadow * weight;
            totalWeight += weight;
        }
    }
    
    return totalWeight > 0.0 ? shadowSum / totalWeight : 1.0;
}

static float CalculateShadowCascaded(float3 fragPosWS, float3 normalWS, float3 lightDirWS, float fragDepthVS)
{
    if (fragDepthVS < 0.0) return 1.0;

    float shadow = 1.0;
    float texelSize = 1.0 / 4096.0;
    float leakReduction = uVSMLeakReduction;

    if (fragDepthVS < uCascadeDepth0)
    {
        float4 lp = mul(uLightSpaceMatrix0, float4(fragPosWS, 1.0));
        float3 proj = lp.xyz / lp.w;
        proj = proj * 0.5 + 0.5;
        if (proj.z <= 1.0 && all(proj.xy >= 0.0) && all(proj.xy <= 1.0))
            shadow = (uSoftShadows == 0) ? EVSMShadow(proj.xy, proj.z, leakReduction) : EVSMShadowPCF(uShadowMap0, proj.xy, proj.z, leakReduction, texelSize);
    }
    else if (uCascadeCount > 1 && fragDepthVS < uCascadeDepth1)
    {
        float4 lp = mul(uLightSpaceMatrix1, float4(fragPosWS, 1.0));
        float3 proj = lp.xyz / lp.w;
        proj = proj * 0.5 + 0.5;
        if (proj.z <= 1.0 && all(proj.xy >= 0.0) && all(proj.xy <= 1.0))
        {
            float shadowCurrent = (uSoftShadows == 0) ? EVSMShadow(proj.xy, proj.z, leakReduction) : EVSMShadowPCF(uShadowMap1, proj.xy, proj.z, leakReduction, texelSize);
            float blendRange = (uCascadeDepth1 - uCascadeDepth0) * uCascadeBlendArea;
            if (blendRange > 0.0 && fragDepthVS < uCascadeDepth0 + blendRange)
            {
                float4 lp0 = mul(uLightSpaceMatrix0, float4(fragPosWS, 1.0));
                float3 proj0 = lp0.xyz / lp0.w;
                proj0 = proj0 * 0.5 + 0.5;
                float shadowPrev = shadowCurrent;
                if (proj0.z <= 1.0 && all(proj0.xy >= 0.0) && all(proj0.xy <= 1.0))
                    shadowPrev = (uSoftShadows == 0) ? EVSMShadow(proj0.xy, proj0.z, leakReduction) : EVSMShadowPCF(uShadowMap0, proj0.xy, proj0.z, leakReduction, texelSize);
                float t = clamp((fragDepthVS - uCascadeDepth0) / blendRange, 0.0, 1.0);
                shadow = lerp(shadowPrev, shadowCurrent, t);
            }
            else shadow = shadowCurrent;
        }
    }
    else if (uCascadeCount > 2 && fragDepthVS < uCascadeDepth2)
    {
        float4 lp = mul(uLightSpaceMatrix2, float4(fragPosWS, 1.0));
        float3 proj = lp.xyz / lp.w;
        proj = proj * 0.5 + 0.5;
        if (proj.z <= 1.0 && all(proj.xy >= 0.0) && all(proj.xy <= 1.0))
            shadow = (uSoftShadows == 0) ? EVSMShadow(proj.xy, proj.z, leakReduction) : EVSMShadowPCF(uShadowMap2, proj.xy, proj.z, leakReduction, texelSize);
    }
    else if (uCascadeCount > 3 && fragDepthVS < uCascadeDepth3)
    {
        float4 lp = mul(uLightSpaceMatrix3, float4(fragPosWS, 1.0));
        float3 proj = lp.xyz / lp.w;
        proj = proj * 0.5 + 0.5;
        if (proj.z <= 1.0 && all(proj.xy >= 0.0) && all(proj.xy <= 1.0))
            shadow = (uSoftShadows == 0) ? EVSMShadow(proj.xy, proj.z, leakReduction) : EVSMShadowPCF(uShadowMap3, proj.xy, proj.z, leakReduction, texelSize);
    }

    return shadow;
}

VSOut VSMain(VSIn input)
{
    VSOut o;
    float4 posWS = mul(uModel, float4(input.Position, 1.0));
    o.FragPosWS = posWS.xyz;
    float3x3 normalMat = (float3x3)uModel;
    o.NormalWS = mul(normalMat, input.Normal);
    o.TexCoord = input.TexCoord;
    float4 posVS = mul(uView, float4(o.FragPosWS, 1.0));
    o.FragDepthVS = -posVS.z;
    o.FragPosLightSpace0 = mul(uLightSpaceMatrix0, float4(o.FragPosWS, 1.0));
    o.FragPosLightSpace1 = mul(uLightSpaceMatrix1, float4(o.FragPosWS, 1.0));
    o.FragPosLightSpace2 = mul(uLightSpaceMatrix2, float4(o.FragPosWS, 1.0));
    o.FragPosLightSpace3 = mul(uLightSpaceMatrix3, float4(o.FragPosWS, 1.0));
    o.PositionCS = mul(uMVP, float4(input.Position, 1.0));
    return o;
}

float4 PSMain(VSOut input) : SV_Target
{
    float4 color = uColor;
    if (uUseTexture != 0)
    {
        float2 transformedUV = (input.TexCoord / max(uUVScale, float2(0.0001, 0.0001))) + uUVOffset;
        color = uTexture.Sample(uTextureSampler, transformedUV) * uColor;
    }

    float3 viewDir = normalize(-input.FragPosWS);
    float3 normal = normalize(input.NormalWS);
    float3 albedo = color.rgb * (1.0 - uMetallic);
    float3 metallic = color.rgb * uMetallic;
    float3 emission = uEmission.rgb;
    float3 ambient = albedo * 0.2;
    float3 direct = float3(0.0, 0.0, 0.0);

    int count = min(uLightCount, MAX_LIGHTS);
    for (int i = 0; i < count; i++)
    {
        int lt = uLightTypes[i];
        float3 radiance = uLightColors[i];
        if (length(radiance) < 0.001) continue;

        float3 lightDir;
        float shadow = 1.0;

        if (lt == 0)
        {
            lightDir = normalize(-uLightDirections[i]);
            if (uUseShadows != 0 && i == uShadowLightIndex)
            {
                float shadowRaw = (uUseCascadedShadows != 0)
                    ? CalculateShadowCascaded(input.FragPosWS, normal, lightDir, input.FragDepthVS)
                    : 1.0;
                shadow = smootherstep(0.0, 1.0, shadowRaw);
                shadow = lerp(1.0, shadow, uShadowOpacity);
            }
        }
        else
        {
            float3 toLight = uLightPositions[i] - input.FragPosWS;
            float dist = length(toLight);
            if (dist < 0.0001) continue;
            float range = max(uLightRanges[i], 0.001);
            if (dist > range) continue;
            lightDir = toLight / dist;
            float attenuation = 1.0 / (1.0 + dist * dist);
            radiance *= attenuation;
            if (lt == 2)
            {
                float cosTheta = dot(normalize(uLightDirections[i]), normalize(input.FragPosWS - uLightPositions[i]));
                float spot = smoothstep(uSpotCosAngles[i], min(1.0, uSpotCosAngles[i] + 0.05), cosTheta);
                radiance *= spot;
            }
        }

        float NdotL = max(dot(normal, lightDir), 0.0);
        if (NdotL <= 0.0) continue;

        float3 reflectDir = reflect(-lightDir, normal);
        float spec = pow(max(dot(viewDir, reflectDir), 0.0), (1.0 - uRoughness) * 128.0 + 8.0);
        spec *= uSpecular;

        float3 contrib = (albedo * NdotL + metallic * spec * uSpecular) * shadow;
        direct += contrib * radiance;
    }

    float3 finalRgb = ambient + direct + emission;
    return float4(finalRgb, color.a);
}
