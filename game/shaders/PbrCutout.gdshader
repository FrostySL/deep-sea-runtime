shader_type spatial;
render_mode cull_disabled, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D spec_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gloss_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D emissive_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D emissive_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D opacity_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rim_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;

uniform bool has_albedo = false;
uniform bool has_normal = false;
uniform bool has_spec_mask = false;
uniform bool has_gloss_mask = false;
uniform bool has_emissive = false;
uniform bool has_emissive_mask = false;
uniform bool has_opacity = false;
uniform bool has_rim = false;

uniform int spec_mask_ch = 1;
uniform int gloss_mask_ch = 1;
uniform int emissive_mask_ch = 1;
uniform int opacity_ch = 0;

uniform vec4 diffuse_color : source_color = vec4(1.0);
uniform vec4 emissive_color : source_color = vec4(1.0);
uniform float emissive_energy = 0.0;
uniform float rim_energy = 0.0;
uniform float base_roughness = 0.78;
uniform float base_metallic = 0.0;
uniform float base_specular = 0.35;
uniform float alpha_scissor = 0.45;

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
    vec4 alb = has_albedo ? texture(albedo_tex, UV) : vec4(1.0);
    float op = has_opacity ? pick_ch(texture(opacity_tex, UV), opacity_ch) : alb.a;

    vec3 em = vec3(0.0);
    float em_vis = 0.0;
    if (has_emissive && emissive_energy > 0.001) {
        float em_m = has_emissive_mask ? pick_ch(texture(emissive_mask_tex, UV), emissive_mask_ch) : 1.0;
        vec3 em_sample = texture(emissive_tex, UV).rgb * emissive_color.rgb * em_m;
        em_vis = max(em_sample.r, max(em_sample.g, em_sample.b));
        em += compress_neon_hdr(em_sample * emissive_energy);
    }

    // Preserve emissive-only neon borders whose diffuse alpha is zero (e.g. NeonA_New red/blue frame)
    // while still writing opaque depth to occlude additive light beams behind the sign.
    if (max(op, em_vis) < alpha_scissor) {
        discard;
    }

    ALBEDO = alb.rgb * diffuse_color.rgb;

    if (has_normal) {
        vec3 n = texture(normal_tex, UV).rgb;
        NORMAL_MAP = vec3(n.r, 1.0 - n.g, n.b);
        NORMAL_MAP_DEPTH = 1.0;
    }

    float spec_m = has_spec_mask ? pick_ch(texture(spec_mask_tex, UV), spec_mask_ch) : 1.0;
    float gloss_m = has_gloss_mask ? pick_ch(texture(gloss_mask_tex, UV), gloss_mask_ch) : 1.0;
    ROUGHNESS = clamp(mix(0.95, base_roughness, spec_m * gloss_m), 0.18, 0.98);
    METALLIC = clamp(base_metallic * spec_m, 0.0, 0.90);
    SPECULAR = clamp(base_specular * spec_m, 0.02, 0.65);

    if (has_rim && rim_energy > 0.001) {
        float fresnel = pow(1.0 - clamp(dot(normalize(NORMAL), normalize(VIEW)), 0.0, 1.0), 3.4);
        em += texture(rim_tex, UV).rgb * fresnel * rim_energy;
    }
    EMISSION = em;
}
