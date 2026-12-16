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
uniform bool normal_is_dxt5n = false;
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
uniform vec4 color_cycle_a : source_color = vec4(1.0);
uniform vec4 color_cycle_b : source_color = vec4(1.0);
uniform float color_cycle_freq = 0.0;

vec3 compress_neon_hdr(vec3 raw_em, float energy_hint) {
    float peak = max(raw_em.r, max(raw_em.g, raw_em.b));
    if (peak <= 0.72) return raw_em;
    vec3 chroma = raw_em / peak;
    float min_ch = min(chroma.r, min(chroma.g, chroma.b));
    float sat = clamp(1.0 - min_ch, 0.0, 1.0);
    float color_w = smoothstep(0.14, 0.34, sat);
    vec3 pure_hue = (chroma - vec3(min_ch)) / max(1.0 - min_ch, 0.001);
    float desat_undo = color_w * clamp((peak - 0.72) * 0.62, 0.0, 0.92);
    float warm_bulb = smoothstep(1.20, 1.85, energy_hint)
        * smoothstep(0.75, 1.35, peak)
        * smoothstep(0.92, 0.99, chroma.r)
        * smoothstep(0.55, 0.78, chroma.g)
        * (1.0 - smoothstep(0.70, 0.90, chroma.b));
    float warm_incand = smoothstep(3.50, 5.00, energy_hint)
        * smoothstep(0.85, 1.45, peak)
        * smoothstep(0.42, 0.65, chroma.g)
        * (1.0 - smoothstep(0.68, 0.88, chroma.b))
        * smoothstep(0.92, 0.99, chroma.r);
    vec3 vivid_chroma = mix(mix(chroma, pure_hue, desat_undo), chroma, max(warm_incand * 0.65, warm_bulb * 0.35));
    float sat_w = smoothstep(0.15, 0.38, sat);
    float base_cap = mix(1.55, 2.65, sat_w);
    float bulb_cap = mix(base_cap, 3.10, warm_bulb);
    float max_peak = mix(bulb_cap, 6.80, warm_incand);
    float white_peak = 0.72 + log(1.0 + (peak - 0.72) * 0.48) * 0.50;
    float neon_peak = 0.72 + log(1.0 + (peak - 0.72) * 0.95) * 0.95;
    float bulb_peak = 0.72 + log(1.0 + (peak - 0.72) * 1.45) * 1.25;
    float lamp_peak = 0.72 + log(1.0 + (peak - 0.72) * 4.50) * 2.90;
    float compressed_peak = mix(mix(mix(white_peak, neon_peak, sat_w), bulb_peak, warm_bulb), lamp_peak, warm_incand);
    return vivid_chroma * min(compressed_peak, max_peak);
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
        vec4 n_raw = texture(normal_tex, UV);
        if (normal_is_dxt5n) {
            vec2 n_xy = vec2(n_raw.a, 1.0 - n_raw.g);
            vec2 n_s = n_xy * 2.0 - 1.0;
            float n_z = sqrt(max(0.0, 1.0 - clamp(dot(n_s, n_s), 0.0, 1.0)));
            NORMAL_MAP = vec3(n_xy, n_z * 0.5 + 0.5);
        } else {
            NORMAL_MAP = vec3(n_raw.r, 1.0 - n_raw.g, n_raw.b);
        }
        bool is_clear_cabin_glass = glass_fresnel > 0.001 && glass_backlight <= 0.001;
        NORMAL_MAP_DEPTH = is_clear_cabin_glass ? 0.20 : 0.85;
    }

    float spec_m = has_spec_mask ? pick_ch(texture(spec_mask_tex, UV), spec_mask_ch) : 1.0;
    float gloss_m = has_gloss_mask ? pick_ch(texture(gloss_mask_tex, UV), gloss_mask_ch) : 1.0;
    ROUGHNESS = clamp(mix(0.65, base_roughness, spec_m * gloss_m), 0.06, 0.90);
    METALLIC = clamp(base_metallic * spec_m, 0.0, 0.85);
    float fres = 0.0;
    float effective_op = shaped_op;
    float exterior_streak = 0.0;
    vec3 premult_glass_refl = vec3(0.0);
    vec3 em_total = vec3(0.0);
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
            // while preserving visible cool sea-glass reflection & diagonal WindowSpec sheen on
            // thick cabin doors when viewed against dark exterior docks.
            bool is_exterior_sheen_glass = glass_fresnel >= 0.35;
            if (is_exterior_sheen_glass) {
                fres = 0.03 + 0.97 * pow(1.0 - ndv, 2.75);
                float grazing = smoothstep(0.10, 0.86, fres);
                float rim_grazing = smoothstep(0.14, 0.72, fres);
                float grime_chroma = clamp((max(alb.r, alb.g) - alb.b) * 1.4, 0.0, 1.0);
                exterior_streak = clamp(grime_chroma * smoothstep(0.32, 0.56, op), 0.0, 1.0);
                float bevel_rough = mix(base_roughness, 0.10, rim_grazing * (0.45 + 0.55 * spec_m));
                ROUGHNESS = clamp(mix(bevel_rough, 0.26, exterior_streak) + (1.0 - spec_m) * 0.05, 0.09, 0.32);
                ALBEDO = mix(ALBEDO, glass_tint, clamp(0.22 + grazing * 0.42, 0.0, 0.68));
                // Keep straight-on center view optically clean (no interior-lamp glare dot) while
                // letting curved beveled cabin glass catch sleek grazing neon/city specular glints.
                SPECULAR = clamp(rim_grazing * (base_specular * (0.45 + 0.55 * spec_m) + glass_fresnel * 0.62), 0.01, 0.88);
                vec3 refl = reflect(-normalize(VIEW), normalize(NORMAL));
                float sky_band = smoothstep(-0.30, 0.75, refl.y);
                float spec_streak = spec_m * spec_m;
                premult_glass_refl = mix(glass_tint, vec3(0.86, 0.96, 0.94), clamp(grazing + spec_streak * 0.55, 0.0, 1.0)) *
                                     (0.008 + grazing * 0.038 + rim_grazing * spec_streak * 0.022 + spec_streak * (0.020 + 0.010 * sky_band) + exterior_streak * 0.014);
            } else {
                fres = 0.02 + 0.98 * pow(1.0 - ndv, 3.6);
                float grazing = smoothstep(0.18, 0.88, fres);
                ALBEDO = mix(ALBEDO, glass_tint, grazing * 0.35);
                float spec_vis = clamp(0.03 + shaped_op * 0.65 + grazing * 0.85, 0.03, 0.90);
                SPECULAR = clamp(base_specular * spec_m * spec_vis + grazing * glass_fresnel * 0.55, 0.01, 0.82);
            }
        }
    } else {
        SPECULAR = clamp(base_specular * spec_m, 0.0, 0.90);
    }

    float em_alpha_boost = 0.0;
    if (has_emissive && emissive_energy > 0.001) {
        float em_m = has_emissive_mask ? pick_ch(texture(emissive_mask_tex, UV), emissive_mask_ch) : 1.0;
        vec3 em_tex_rgb = texture(emissive_tex, UV).rgb;
        float tex_pk = max(em_tex_rgb.r, max(em_tex_rgb.g, em_tex_rgb.b));
        float black_floor_gate = smoothstep(0.015, 0.060, tex_pk);
        float window_lift = glass_backlight > 0.001 ? 1.0 : (1.0 + black_floor_gate * 0.55 * smoothstep(1.15, 2.00, emissive_energy));
        vec3 em_col = color_cycle_freq > 0.0001
            ? mix(color_cycle_a.rgb, color_cycle_b.rgb, 0.5 + 0.5 * sin(TIME * color_cycle_freq * 6.2831853))
            : emissive_color.rgb;
        vec3 raw_em = em_tex_rgb * em_col * emissive_energy * window_lift * em_m;
        vec3 comp_em = compress_neon_hdr(raw_em, emissive_energy);
        float frag_dist = length(VERTEX);
        if (frag_dist > 165.0 && glass_backlight <= 0.001) {
            float far_fade = smoothstep(165.0, 340.0, frag_dist);
            float ep = max(comp_em.r, max(comp_em.g, comp_em.b));
            if (ep > 0.001) {
                float far_cap = mix(ep, min(ep, 1.35), far_fade);
                comp_em *= (far_cap / ep);
            }
        }
        em_total += comp_em;
        float em_peak = max(comp_em.r, max(comp_em.g, comp_em.b));
        float boost_scale = glass_backlight > 0.001 ? 0.30 : 0.75;
        em_alpha_boost = clamp(em_peak * boost_scale, 0.0, glass_backlight > 0.001 ? 0.62 : 0.96);
    }

    float base_alpha = effective_op * opacity_scale;
    float fres_alpha = glass_fresnel > 0.001
        ? (glass_backlight > 0.001
            ? fres * glass_fresnel * 0.45
            : (glass_fresnel >= 0.35
                ? clamp((0.06 + smoothstep(0.14, 0.88, fres) * 0.36) * glass_fresnel, 0.0, 0.34)
                : smoothstep(0.10, 0.92, fres) * glass_fresnel * 0.46))
        : 0.0;
    float final_alpha = clamp(max(max(base_alpha, fres_alpha) + base_alpha * fres * 0.22, em_alpha_boost), 0.0, 0.96);
    ALPHA = final_alpha;
    // In Godot blend_mix, EMISSION is multiplied by ALPHA at framebuffer blend; dividing by
    // max(final_alpha, 0.08) yields physically premultiplied additive glass reflection (readable
    // over dark exterior dock masonry while keeping bright Rapture interior views crystal clear).
    if (dot(premult_glass_refl, premult_glass_refl) > 0.000001) {
        em_total += premult_glass_refl / max(final_alpha, 0.08);
    }
    EMISSION = em_total;
}
