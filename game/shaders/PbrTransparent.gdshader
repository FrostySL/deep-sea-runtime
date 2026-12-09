shader_type spatial;
render_mode cull_back, blend_mix, depth_draw_never, diffuse_burley, specular_schlick_ggx;

uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D spec_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gloss_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D emissive_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D emissive_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D opacity_tex : filter_linear_mipmap_anisotropic, repeat_enable;

uniform bool has_albedo = false;
uniform bool has_normal = false;
uniform bool has_spec_mask = false;
uniform bool has_gloss_mask = false;
uniform bool has_emissive = false;
uniform bool has_emissive_mask = false;
uniform bool has_opacity = false;

uniform int spec_mask_ch = 1;
uniform int gloss_mask_ch = 1;
uniform int emissive_mask_ch = 1;
uniform int opacity_ch = 0;

uniform vec4 diffuse_color : source_color = vec4(1.0);
uniform vec4 emissive_color : source_color = vec4(1.0);
uniform float emissive_energy = 0.0;
uniform float base_roughness = 0.16;
uniform float base_metallic = 0.12;
uniform float base_specular = 0.45;
uniform float opacity_scale = 0.85;
uniform float glass_fresnel = 0.0;
uniform float glass_grime_power = 1.0;
uniform float glass_backlight = 0.0;
uniform vec3 glass_tint = vec3(0.76, 0.86, 0.88);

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
    float shaped_op = glass_grime_power > 1.001 ? pow(clamp(op, 0.0, 1.0), glass_grime_power) : op;

    ALBEDO = alb.rgb * diffuse_color.rgb;

    if (has_normal) {
        vec3 n = texture(normal_tex, UV).rgb;
        NORMAL_MAP = vec3(n.r, 1.0 - n.g, n.b);
        bool is_clear_cabin_glass = glass_fresnel > 0.001 && glass_backlight <= 0.001;
        NORMAL_MAP_DEPTH = is_clear_cabin_glass ? 0.20 : 0.85;
    }

    float spec_m = has_spec_mask ? pick_ch(texture(spec_mask_tex, UV), spec_mask_ch) : 1.0;
    float gloss_m = has_gloss_mask ? pick_ch(texture(gloss_mask_tex, UV), gloss_mask_ch) : 1.0;
    ROUGHNESS = clamp(mix(0.65, base_roughness, spec_m * gloss_m), 0.06, 0.90);
    METALLIC = clamp(base_metallic * spec_m, 0.0, 0.85);
    float fres = 0.0;
    float effective_op = shaped_op;
    if (glass_fresnel > 0.001) {
        float ndv = clamp(abs(dot(normalize(NORMAL), normalize(VIEW))), 0.0, 1.0);
        if (glass_backlight > 0.001) {
            fres = 0.03 + 0.97 * pow(1.0 - ndv, 3.0);
            effective_op = max(shaped_op, 0.56);
            ALBEDO = mix(ALBEDO, glass_tint, clamp(0.45 + fres * 0.35, 0.0, 0.80));
            // Architectural frosted underwater glass forward-scatters interior tunnel lights;
            // floor effective opacity so dark specular masks do not starve backlight transmission.
            BACKLIGHT = mix(ALBEDO, glass_tint, 0.52) * glass_backlight * (0.78 + shaped_op * 0.45);
            SPECULAR = clamp(base_specular * spec_m + fres * glass_fresnel * 0.55, 0.0, 0.92);
        } else {
            // Clear/condensation cabin glass: keep straight-on center optically clean and avoid
            // additive PBR specular flooding dark interiors through condensation normal maps,
            // while preserving visible exterior glass sheen on high-Fresnel cabin doors.
            bool is_exterior_sheen_glass = glass_fresnel >= 0.35;
            fres = 0.02 + 0.98 * pow(1.0 - ndv, is_exterior_sheen_glass ? 2.8 : 3.6);
            float grazing = smoothstep(is_exterior_sheen_glass ? 0.08 : 0.18, 0.88, fres);
            ALBEDO = mix(ALBEDO, glass_tint, grazing * (is_exterior_sheen_glass ? 0.48 : 0.35));
            float spec_floor = is_exterior_sheen_glass ? 0.24 : 0.03;
            float spec_vis = clamp(spec_floor + shaped_op * 0.65 + grazing * 0.85, spec_floor, 0.90);
            SPECULAR = clamp(base_specular * spec_m * spec_vis + grazing * glass_fresnel * 0.55, 0.01, 0.82);
        }
    } else {
        SPECULAR = clamp(base_specular * spec_m, 0.0, 0.90);
    }

    float em_alpha_boost = 0.0;
    if (has_emissive && emissive_energy > 0.001) {
        float em_m = has_emissive_mask ? pick_ch(texture(emissive_mask_tex, UV), emissive_mask_ch) : 1.0;
        vec3 raw_em = texture(emissive_tex, UV).rgb * emissive_color.rgb * emissive_energy * em_m;
        vec3 comp_em = compress_neon_hdr(raw_em);
        EMISSION = comp_em;
        float em_peak = max(comp_em.r, max(comp_em.g, comp_em.b));
        float boost_scale = glass_backlight > 0.001 ? 0.30 : 0.75;
        em_alpha_boost = clamp(em_peak * boost_scale, 0.0, glass_backlight > 0.001 ? 0.62 : 0.96);
    }

    float base_alpha = effective_op * opacity_scale;
    float fres_alpha = glass_fresnel > 0.001
        ? (glass_backlight > 0.001
            ? fres * glass_fresnel * 0.45
            : (glass_fresnel >= 0.35
                ? (0.08 + smoothstep(0.05, 0.88, fres) * 0.42) * glass_fresnel
                : smoothstep(0.10, 0.92, fres) * glass_fresnel * 0.46))
        : 0.0;
    ALPHA = clamp(max(max(base_alpha, fres_alpha) + base_alpha * fres * 0.22, em_alpha_boost), 0.0, 0.96);
}
