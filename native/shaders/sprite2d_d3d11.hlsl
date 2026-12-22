cbuffer CameraPush : register(b0) {
    column_major float4x4 view_proj;
    uint instance_offset;
    uint unlit_mode;
    uint2 _pad;
};

cbuffer LightingBuffer : register(b1) {
    float4 ambient_rgb_int;
    float4 flags_and_count;     // x = lighting_enabled, y = light_count
    float4 pos_rad_int[32];     // x, y, radius, intensity
    float4 col_fall[32];        // r, g, b, falloff
};

cbuffer BloomPush : register(b2) {
    float4 bloom_params0;       // x = mode, y = threshold, z = intensity
    float4 bloom_params1;       // xy = texel_step
};

struct SpriteInstance {
    float4 pos_size;   // xy = center pos, zw = width/height
    float4 pivot_rot;  // xy = pivot (0..1), z = rotation_rad, w = z_depth
    float4 uv_rect;    // xy = uv min, zw = uv size
    float4 color;      // rgba 0..1
};

StructuredBuffer<SpriteInstance> u_sprites : register(t0);
Texture2D u_tex : register(t1);
Texture2D u_tex1 : register(t2);
SamplerState u_samp : register(s0);
SamplerState u_linear_samp : register(s1);

struct VSIn {
    uint vertex_id   : SV_VertexID;
    uint instance_id : SV_InstanceID;
};

struct VSOut {
    float4 pos       : SV_POSITION;
    float2 uv        : TEXCOORD0;
    float4 color     : COLOR0;
    float2 world_pos : TEXCOORD1;
};

VSOut VSMain(VSIn input) {
    const float2 corners[6] = {
        float2(0.0f, 0.0f),
        float2(1.0f, 0.0f),
        float2(1.0f, 1.0f),
        float2(0.0f, 0.0f),
        float2(1.0f, 1.0f),
        float2(0.0f, 1.0f)
    };

    uint vert_id = input.vertex_id % 6u;
    SpriteInstance s = u_sprites[instance_offset + input.instance_id];
    float2 corner = corners[vert_id];

    float2 local_pos = (corner - s.pivot_rot.xy) * s.pos_size.zw;
    float c = cos(s.pivot_rot.z);
    float sn = sin(s.pivot_rot.z);
    float2 rotated = float2(local_pos.x * c - local_pos.y * sn,
                            local_pos.x * sn + local_pos.y * c);
    float2 world_pos = s.pos_size.xy + rotated;

    VSOut o;
    o.uv = s.uv_rect.xy + float2(corner.x, 1.0f - corner.y) * s.uv_rect.zw;
    o.color = s.color;
    o.world_pos = world_pos;
    o.pos = mul(view_proj, float4(world_pos, s.pivot_rot.w, 1.0f));
    return o;
}

float4 PSMain(VSOut input) : SV_TARGET {
    float4 texel = u_tex.Sample(u_samp, input.uv);
    float4 final_col = texel * input.color;
    if (final_col.a < 0.004f) {
        discard;
    }

    if (unlit_mode == 0u && flags_and_count.x > 0.5f) {
        float3 light_sum = ambient_rgb_int.rgb * ambient_rgb_int.w;
        int count = (int)(flags_and_count.y + 0.5f);
        [loop]
        for (int i = 0; i < 32; ++i) {
            if (i >= count) {
                break;
            }
            float4 pr = pos_rad_int[i];
            float4 cf = col_fall[i];
            float rad = max(pr.z, 0.001f);
            float dist = length(pr.xy - input.world_pos);
            if (dist < rad) {
                float norm_d = saturate(1.0f - (dist / rad));
                float atten = pow(norm_d, max(cf.w, 0.25f));
                light_sum += cf.rgb * (pr.w * atten);
            }
        }
        final_col.rgb *= light_sum;
    }

    return final_col;
}

struct BloomVSOut {
    float4 pos : SV_POSITION;
    float2 uv  : TEXCOORD0;
};

BloomVSOut BloomVS(uint vertex_id : SV_VertexID) {
    BloomVSOut o;
    float2 uv = float2((float)((vertex_id << 1) & 2u), (float)(vertex_id & 2u));
    o.uv = uv;
    o.pos = float4(uv.x * 2.0f - 1.0f, 1.0f - uv.y * 2.0f, 0.0f, 1.0f);
    return o;
}

float4 BloomPS(BloomVSOut input) : SV_TARGET {
    int mode = (int)(bloom_params0.x + 0.5f);
    if (mode == 0) {
        float3 c = u_tex.Sample(u_linear_samp, input.uv).rgb;
        float lum = max(c.r, max(c.g, c.b));
        float th = bloom_params0.y;
        float soft = saturate((lum - th + 0.15f) / 0.15f);
        float w = max(lum - th, 0.0f) + 0.15f * soft * soft;
        float3 bright = c * (w / max(lum, 1e-4f));
        return float4(max(bright, float3(0.0f, 0.0f, 0.0f)), 1.0f);
    } else if (mode == 1) {
        const float weights[5] = { 0.227027f, 0.1945946f, 0.1216216f, 0.054054f, 0.016216f };
        float2 step_uv = bloom_params1.xy;
        float3 result = u_tex.Sample(u_linear_samp, input.uv).rgb * weights[0];
        [unroll]
        for (int i = 1; i < 5; ++i) {
            float2 off = step_uv * (float)i;
            result += u_tex.Sample(u_linear_samp, input.uv + off).rgb * weights[i];
            result += u_tex.Sample(u_linear_samp, input.uv - off).rgb * weights[i];
        }
        return float4(result, 1.0f);
    } else {
        float3 scene = u_tex.Sample(u_linear_samp, input.uv).rgb;
        float3 bloom = u_tex1.Sample(u_linear_samp, input.uv).rgb * bloom_params0.z;
        float3 combined = scene + bloom;
        float3 mapped = combined / (float3(1.0f, 1.0f, 1.0f) + max(combined - float3(1.0f, 1.0f, 1.0f), float3(0.0f, 0.0f, 0.0f)) * 0.6f);
        return float4(saturate(mapped), 1.0f);
    }
}
