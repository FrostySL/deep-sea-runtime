shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;

uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D spec_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gloss_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D emissive_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D emissive_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rim_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;

uniform bool has_albedo = false;
uniform bool has_normal = false;
uniform bool has_spec_mask = false;
uniform bool has_gloss_mask = false;
uniform bool has_emissive = false;
uniform bool has_emissive_mask = false;
uniform bool has_rim = false;

uniform int spec_mask_ch = 1;
uniform int gloss_mask_ch = 1;
uniform int emissive_mask_ch = 1;

uniform vec4 diffuse_color : source_color = vec4(1.0);
uniform vec4 emissive_color : source_color = vec4(1.0);
uniform float emissive_energy = 0.0;
uniform float rim_energy = 0.0;
uniform float base_roughness = 0.78;
uniform float base_metallic = 0.0;
uniform float base_specular = 0.35;
uniform float spec_mask_gain = 1.0;
uniform vec3 specular_color_tint = vec3(1.0);
uniform float specular_tint_strength = 0.0;
uniform float specular_energy_boost = 1.0;
uniform float emissive_override_multiplier = 1.0;
uniform vec3 emissive_override_tint = vec3(1.0);
uniform vec3 dynamic_light_emissive = vec3(0.0);
uniform vec2 uv_pan_speed = vec2(0.0);
uniform vec2 uv_scale_amp = vec2(0.0);
uniform float uv_rotate_speed = 0.0;
uniform vec4 color_cycle_a : source_color = vec4(1.0);
uniform vec4 color_cycle_b : source_color = vec4(1.0);
uniform float color_cycle_freq = 0.0;

vec2 animate_uv(vec2 base_uv) {
    vec2 uv = base_uv;
    if (abs(uv_rotate_speed) > 0.0001 || dot(uv_scale_amp, uv_scale_amp) > 0.000001) {
        vec2 centered = uv - vec2(0.5);
        if (dot(uv_scale_amp, uv_scale_amp) > 0.000001) {
            vec2 scale = max(vec2(0.05), vec2(1.0) + uv_scale_amp * sin(TIME * 2.0));
            centered *= scale;
        }
        if (abs(uv_rotate_speed) > 0.0001) {
            float ang = TIME * uv_rotate_speed;
            float c = cos(ang);
            float sn = sin(ang);
            centered = vec2(centered.x * c - centered.y * sn, centered.x * sn + centered.y * c);
        }
        uv = centered + vec2(0.5);
    }
    return uv + uv_pan_speed * TIME;
}

vec3 compress_neon_hdr(vec3 raw_em) {
    float peak = max(raw_em.r, max(raw_em.g, raw_em.b));
    if (peak <= 1.0) return raw_em;
    vec3 chroma = raw_em / peak;
    float sat_exp = 1.0 + clamp((peak - 1.0) * 0.24, 0.0, 1.15);
    vec3 vivid_chroma = pow(clamp(chroma, vec3(0.0), vec3(1.0)), vec3(sat_exp));
    float compressed_peak = 1.0 + log(1.0 + (peak - 1.0) * 0.55) * 0.72;
    return vivid_chroma * min(compressed_peak, 2.05);
}

float pick_ch(vec4 c, int ch) {
    if (ch < 0) return dot(c.rgb, vec3(0.299, 0.587, 0.114));
    if (ch == 0) return c.a;
    if (ch == 1) return c.r;
    if (ch == 2) return c.g;
    return c.b;
}

void fragment() {
    vec2 anim_uv = animate_uv(UV);
    vec4 alb = has_albedo ? texture(albedo_tex, anim_uv) : vec4(1.0);
    ALBEDO = alb.rgb * diffuse_color.rgb;

    if (has_normal) {
        vec3 n = texture(normal_tex, anim_uv).rgb;
        // DirectX normal map (-Y) -> Godot Vulkan (+Y) directly on GPU (zero CPU decompress!)
        NORMAL_MAP = vec3(n.r, 1.0 - n.g, n.b);
        NORMAL_MAP_DEPTH = 1.0;
    }

    float spec_m = has_spec_mask ? clamp(pick_ch(texture(spec_mask_tex, anim_uv), spec_mask_ch) * spec_mask_gain, 0.0, 1.0) : 1.0;
    float gloss_m = has_gloss_mask ? pick_ch(texture(gloss_mask_tex, anim_uv), gloss_mask_ch) : 1.0;
    if (specular_tint_strength > 0.001) {
        ALBEDO *= mix(vec3(1.0), specular_color_tint, clamp(spec_m * specular_tint_strength * 0.28, 0.0, 0.26));
    }
    ROUGHNESS = clamp(mix(0.95, base_roughness, spec_m * gloss_m), 0.18, 0.98);
    METALLIC = clamp(base_metallic * spec_m, 0.0, 0.90);
    SPECULAR = clamp(base_specular * spec_m, 0.02, 0.65);

    vec3 em = vec3(0.0);
    float em_m = has_emissive_mask ? pick_ch(texture(emissive_mask_tex, anim_uv), emissive_mask_ch) : 1.0;
    vec3 cycle_tint = color_cycle_freq > 0.0001
        ? mix(color_cycle_a.rgb, color_cycle_b.rgb, 0.5 + 0.5 * sin(TIME * color_cycle_freq * 6.2831853))
        : vec3(1.0);
    if (has_emissive && emissive_energy > 0.001) {
        vec3 raw_em = texture(emissive_tex, anim_uv).rgb * emissive_color.rgb * emissive_energy * em_m * emissive_override_tint * emissive_override_multiplier * cycle_tint;
        em += compress_neon_hdr(raw_em);
    }
    if (dot(dynamic_light_emissive, dynamic_light_emissive) > 0.000001) {
        em += dynamic_light_emissive * em_m;
    }
    if (has_rim && rim_energy > 0.001) {
        float fresnel = pow(1.0 - clamp(dot(normalize(NORMAL), normalize(VIEW)), 0.0, 1.0), 3.4);
        em += texture(rim_tex, anim_uv).rgb * fresnel * rim_energy;
    }
    EMISSION = em;
}

void light() {
    float cNdotL = max(dot(NORMAL, LIGHT), 0.0);
    if (cNdotL > 0.0001) {
        vec3 H = normalize(VIEW + LIGHT);
        float cNdotV = max(dot(NORMAL, VIEW), 0.0001);
        float cLdotH = max(dot(LIGHT, H), 0.0);
        float cNdotH = max(dot(NORMAL, H), 0.0);

        // Burley diffuse (matches Godot diffuse_burley).
        float fd90_minus_1 = 2.0 * cLdotH * cLdotH * ROUGHNESS - 0.5;
        float fdV = 1.0 + fd90_minus_1 * pow(1.0 - cNdotV, 5.0);
        float fdL = 1.0 + fd90_minus_1 * pow(1.0 - cNdotL, 5.0);
        DIFFUSE_LIGHT += (1.0 / PI) * fdV * fdL * cNdotL * ATTENUATION * LIGHT_COLOR;

        // Schlick-GGX specular with UE2 SpecularColor tinting on direct highlights.
        float spec_m = has_spec_mask ? clamp(pick_ch(texture(spec_mask_tex, animate_uv(UV)), spec_mask_ch) * spec_mask_gain, 0.0, 1.0) : 1.0;
        float mat_spec = clamp(base_specular * spec_m, 0.02, 0.65);
        float alpha = max(0.002, ROUGHNESS * ROUGHNESS);
        float alpha2 = alpha * alpha;
        float denom = cNdotH * cNdotH * (alpha2 - 1.0) + 1.0;
        float D = alpha2 / (PI * denom * denom);
        float k = (ROUGHNESS + 1.0);
        float k_term = (k * k) * 0.125;
        float g1V = cNdotV / (cNdotV * (1.0 - k_term) + k_term);
        float g1L = cNdotL / (cNdotL * (1.0 - k_term) + k_term);
        float vis = (g1V * g1L) / max(4.0 * cNdotV * cNdotL, 0.0001);
        float tint_w = clamp(spec_m * specular_tint_strength, 0.0, 0.95);
        vec3 spec_tint = mix(vec3(1.0), specular_color_tint, tint_w);
        vec3 F0 = mix(vec3(0.08 * mat_spec) * spec_tint, ALBEDO * mix(vec3(1.0), spec_tint, 0.70), METALLIC);
        vec3 F = F0 + (vec3(1.0) - F0) * pow(1.0 - cLdotH, 5.0);
        // Keep colored specular highlights warm even at grazing Fresnel angles when authored tinted.
        vec3 colored_F = mix(F, F * spec_tint, tint_w * 0.85);
        float boost = mix(1.0, specular_energy_boost, tint_w);
        SPECULAR_LIGHT += D * vis * colored_F * cNdotL * ATTENUATION * LIGHT_COLOR * SPECULAR_AMOUNT * boost;
    }
}
