namespace VideoSeeker.Inspect;

internal static class FrameShaders
{
    // Triángulo que cubre todo el viewport; el píxel convierte YUV a RGB con la matriz que calcula la CPU.
    // En HDR (PQ/HLG) se pasa a lineal, de BT.2020 a BT.709, y se comprime a SDR con un Reinhard extendido.
    // Imagen ampliada: el viewport es la parte de la ventana que ocupa y uvRect la parte del frame que se ve; se lee con
    // bicúbico (Catmull-Rom, como mpv con scale=catmull_rom) o, muy ampliada, píxel a píxel (vecino más cercano).
    public const string Source = """
        Texture2D<float>  texLuma   : register(t0);
        Texture2D<float2> texChroma : register(t1);
        Texture2D<float4> texRgb    : register(t2);
        SamplerState samp : register(s0);

        cbuffer Params : register(b0)
        {
            float4 rowR;
            float4 rowG;
            float4 rowB;
            int layout;     // 0 = luma + croma, 1 = RGB
            int transfer;   // 0 = SDR, 1 = PQ, 2 = HLG
            float peak;     // pico del HDR relativo al blanco SDR
            int filter;     // 0 = bilineal, 1 = Catmull-Rom, 2 = vecino más cercano (luma) y bilineal (croma)
            float4 uvRect;  // x, y, ancho, alto de la parte del frame que se ve
            float2 lumaSize;   // tamaño en texels de la luma (o del RGB)
            float2 chromaSize; // tamaño en texels de la croma
        };

        struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

        VSOut VS(uint id : SV_VertexID)
        {
            VSOut o;
            float2 uv = float2((id << 1) & 2, id & 2);
            o.uv = uvRect.xy + uv * uvRect.zw;
            o.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
            return o;
        }

        // Catmull-Rom con 9 lecturas bilineales (los 16 texels de alrededor).
        #define DEFINE_CATMULL_ROM(T, NAME) \
        T NAME(Texture2D<T> tex, float2 uv, float2 size) \
        { \
            float2 pos = uv * size; \
            float2 p1 = floor(pos - 0.5) + 0.5; \
            float2 f = pos - p1; \
            float2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f)); \
            float2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f); \
            float2 w2 = f * (0.5 + f * (2.0 - 1.5 * f)); \
            float2 w3 = f * f * (-0.5 + 0.5 * f); \
            float2 w12 = w1 + w2; \
            float2 p0 = (p1 - 1) / size; \
            float2 p3 = (p1 + 2) / size; \
            float2 p12 = (p1 + w2 / w12) / size; \
            T r = tex.SampleLevel(samp, float2(p0.x, p0.y), 0) * w0.x * w0.y; \
            r += tex.SampleLevel(samp, float2(p12.x, p0.y), 0) * w12.x * w0.y; \
            r += tex.SampleLevel(samp, float2(p3.x, p0.y), 0) * w3.x * w0.y; \
            r += tex.SampleLevel(samp, float2(p0.x, p12.y), 0) * w0.x * w12.y; \
            r += tex.SampleLevel(samp, float2(p12.x, p12.y), 0) * w12.x * w12.y; \
            r += tex.SampleLevel(samp, float2(p3.x, p12.y), 0) * w3.x * w12.y; \
            r += tex.SampleLevel(samp, float2(p0.x, p3.y), 0) * w0.x * w3.y; \
            r += tex.SampleLevel(samp, float2(p12.x, p3.y), 0) * w12.x * w3.y; \
            r += tex.SampleLevel(samp, float2(p3.x, p3.y), 0) * w3.x * w3.y; \
            return r; \
        }

        DEFINE_CATMULL_ROM(float, CatmullRomLuma)
        DEFINE_CATMULL_ROM(float2, CatmullRomChroma)
        DEFINE_CATMULL_ROM(float4, CatmullRomRgb)

        // El centro del texel donde cae uv: leído con el filtro bilineal da justo ese texel.
        float2 TexelCenter(float2 uv, float2 size) { return (floor(uv * size) + 0.5) / size; }

        float3 PqToNits(float3 e)
        {
            const float m1 = 0.1593017578125, m2 = 78.84375, c1 = 0.8359375, c2 = 18.8515625, c3 = 18.6875;
            float3 p = pow(max(e, 0), 1 / m2);
            return 10000 * pow(max(p - c1, 0) / (c2 - c3 * p), 1 / m1);
        }

        float3 HlgToNits(float3 e)
        {
            const float a = 0.17883277, b = 0.28466892, c = 0.55991073;
            float3 lin = e <= 0.5 ? e * e / 3 : (exp((e - c) / a) + b) / 12;
            return lin * 1000;
        }

        float4 PS(VSOut i) : SV_Target
        {
            if (layout == 1)
            {
                if (filter == 1)
                    return float4(saturate(CatmullRomRgb(texRgb, i.uv, lumaSize).rgb), 1);
                float2 uvRgb = filter == 2 ? TexelCenter(i.uv, lumaSize) : i.uv;
                return float4(texRgb.SampleLevel(samp, uvRgb, 0).rgb, 1);
            }

            float luma;
            float2 chroma;
            if (filter == 1)
            {
                luma = CatmullRomLuma(texLuma, i.uv, lumaSize);
                chroma = CatmullRomChroma(texChroma, i.uv, chromaSize);
            }
            else
            {
                float2 uv = filter == 2 ? TexelCenter(i.uv, lumaSize) : i.uv;
                luma = texLuma.SampleLevel(samp, uv, 0);
                chroma = texChroma.SampleLevel(samp, uv, 0);
            }
            float4 ycc = float4(luma, chroma, 1);
            float3 rgb = float3(dot(rowR, ycc), dot(rowG, ycc), dot(rowB, ycc));
            if (transfer == 0)
                return float4(saturate(rgb), 1);

            float3 nits = transfer == 1 ? PqToNits(saturate(rgb)) : HlgToNits(saturate(rgb));
            float3 lin2020 = nits / 203;
            float3 lin709 = float3(
                dot(float3( 1.6605, -0.5876, -0.0728), lin2020),
                dot(float3(-0.1246,  1.1329, -0.0083), lin2020),
                dot(float3(-0.0182, -0.1006,  1.1187), lin2020));
            float w2 = peak * peak;
            float3 mapped = lin709 * (1 + lin709 / w2) / (1 + lin709);
            return float4(pow(saturate(mapped), 1 / 2.2), 1);
        }
        """;
}
