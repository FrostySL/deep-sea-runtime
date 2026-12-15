shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;

uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D spec_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D spec_color_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gloss_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D emissive_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D emissive_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rim_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D subsurface_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D subsurface_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;

uniform bool has_albedo = false;
uniform bool has_normal = false;
uniform bool normal_is_dxt5n = false;
uniform bool has_spec_mask = false;
uniform bool has_spec_color_map = false;
uniform bool has_gloss_mask = false;
uniform bool has_emissive = false;
uniform bool has_emissive_mask = false;
uniform bool has_rim = false;
uniform bool has_subsurface = false;
uniform bool has_subsurface_mask = false;

uniform int spec_mask_ch = 1;
uniform int gloss_mask_ch = 1;
uniform int emissive_mask_ch = 1;
uniform int subsurface_mask_ch = 1;

uniform vec4 diffuse_color : source_color = vec4(1.0);
uniform vec4 emissive_color : source_color = vec4(1.0);
uniform float emissive_energy = 0.0;
uniform float rim_energy = 0.0;
uniform vec3 subsurface_color = vec3(1.0);
uniform float subsurface_strength = 0.0;
uniform float base_roughness = 0.78;
uniform float glossiness = 16.0;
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
uniform vec2 uv_pan_osc_amp = vec2(0.0);
uniform float uv_pan_osc_freq = 0.0;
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
    vec2 pan_osc = uv_pan_osc_freq > 0.0001
        ? uv_pan_osc_amp * sin(TIME * uv_pan_osc_freq * 6.2831853)
        : vec2(0.0);
    return uv + uv_pan_speed * TIME + pan_osc;
}

vec3 compress_neon_hdr(vec3 raw_em, float energy_hint) {
    float peak = max(raw_em.r, max(raw_em.g, raw_em.b));
    if (peak <= 0.72) return raw_em;
    vec3 chroma = raw_em / peak;
    float min_ch = min(chroma.r, min(chroma.g, chroma.b));
    float sat = clamp(1.0 - min_ch, 0.0, 1.0);
    // Hue-exact chroma preservation counters ACES Filmic highlight desaturation on colored neon
    // tubes while giving saturated neons and warm bulbs/strips real HDR bloom headroom and
    // keeping low-saturation white interior emissives strictly capped.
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

vec3 sample_spec_color_tint(vec2 uv, out float map_tint_w) {
    map_tint_w = 0.0;
    if (!has_spec_color_map) return vec3(1.0);
    vec3 sc = texture(spec_color_tex, uv).rgb;
    float pk = max(sc.r, max(sc.g, sc.b));
    if (pk <= 0.008) return vec3(1.0);
    vec3 chroma = sc / pk;
    float spread = max(chroma.r, max(chroma.g, chroma.b)) - min(chroma.r, min(chroma.g, chroma.b));
    map_tint_w = smoothstep(0.08, 0.28, spread) * smoothstep(0.008, 0.055, pk);
    return chroma;
}

void fragment() {
    vec2 anim_uv = animate_uv(UV);
    vec4 alb = has_albedo ? texture(albedo_tex, anim_uv) : vec4(1.0);
    ALBEDO = alb.rgb * diffuse_color.rgb;

    if (has_normal) {
        vec4 n_raw = texture(normal_tex, anim_uv);
        if (normal_is_dxt5n) {
            vec2 n_xy = vec2(n_raw.a, 1.0 - n_raw.g);
            vec2 n_s = n_xy * 2.0 - 1.0;
            float n_z = sqrt(max(0.0, 1.0 - clamp(dot(n_s, n_s), 0.0, 1.0)));
            NORMAL_MAP = vec3(n_xy, n_z * 0.5 + 0.5);
        } else {
            // DirectX normal map (-Y) -> Godot Vulkan (+Y) directly on GPU (zero CPU decompress!)
            NORMAL_MAP = vec3(n_raw.r, 1.0 - n_raw.g, n_raw.b);
        }
        NORMAL_MAP_DEPTH = 1.0;
    }

    float spec_m = has_spec_mask ? clamp(pick_ch(texture(spec_mask_tex, anim_uv), spec_mask_ch) * spec_mask_gain, 0.0, 1.0) : 1.0;
    float gloss_m = has_gloss_mask ? pick_ch(texture(gloss_mask_tex, anim_uv), gloss_mask_ch) : 1.0;
    float map_tint_w = 0.0;
    vec3 map_spec_chroma = sample_spec_color_tint(anim_uv, map_tint_w);
    bool is_tinted_highgloss_metal = base_metallic >= 0.44 && specular_tint_strength >= 0.5 && specular_energy_boost >= 1.8;
    if (specular_tint_strength > 0.001) {
        if (is_tinted_highgloss_metal) {
            vec3 tint_floor = mix(vec3(0.14), vec3(0.16) * specular_color_tint, 0.65);
            vec3 warm_metal = max(ALBEDO * 5.2, tint_floor) * mix(vec3(1.0), specular_color_tint, 0.72);
            ALBEDO = mix(ALBEDO, warm_metal, clamp(spec_m * specular_tint_strength * 0.85, 0.0, 0.85));
        } else {
            ALBEDO *= mix(vec3(1.0), specular_color_tint, clamp(spec_m * specular_tint_strength * 0.28, 0.0, 0.26));
        }
    } else if (map_tint_w > 0.001 && base_metallic >= 0.20) {
        vec3 warm_albedo = max(ALBEDO * 1.25, ALBEDO * 0.70 + vec3(0.022) * map_spec_chroma) * mix(vec3(1.0), map_spec_chroma, 0.42);
        ALBEDO = mix(ALBEDO, warm_albedo, clamp(spec_m * map_tint_w * 0.42, 0.0, 0.42));
    }
    float rough_factor = spec_m;
    if (has_gloss_mask) {
        float g_pow = max(1.0, glossiness);
        rough_factor = log2(1.0 + g_pow * clamp(gloss_m, 0.0, 1.0)) / log2(1.0 + g_pow);
    }
    ROUGHNESS = clamp(mix(0.95, base_roughness, rough_factor), 0.18, 0.98);
    METALLIC = clamp(base_metallic * spec_m, 0.0, 0.90);
    SPECULAR = clamp(base_specular * spec_m, 0.02, 0.65);

    vec3 em = vec3(0.0);
    float em_m = has_emissive_mask ? pick_ch(texture(emissive_mask_tex, anim_uv), emissive_mask_ch) : 1.0;
    vec3 cycle_tint = color_cycle_freq > 0.0001
        ? mix(color_cycle_a.rgb, color_cycle_b.rgb, 0.5 + 0.5 * sin(TIME * color_cycle_freq * 6.2831853))
        : vec3(1.0);
    if (has_emissive && emissive_energy > 0.001) {
        // Gentle negative LOD bias preserves crisp distant skyscraper window detail from
        // mipmap averaging without over-sharpening or affecting close-up signs.
        vec3 em_tex_rgb = texture(emissive_tex, anim_uv, -0.35).rgb;
        float tex_pk = max(em_tex_rgb.r, max(em_tex_rgb.g, em_tex_rgb.b));
        float eff_energy = emissive_energy * emissive_override_multiplier;
        // DXT1 black-floor-safe lift: strictly gated above ~0.015 linear so dark DXT1 wall blocks
        // (e.g. light_wall_emissive p50=5..8/255) never lift while lit skyscraper windows and
        // docking strips cross cleanly into crisp HDR bloom.
        float black_floor_gate = smoothstep(0.015, 0.060, tex_pk);
        float window_lift = 1.0 + black_floor_gate * 0.55 * smoothstep(1.15, 2.00, eff_energy);
        vec3 raw_em = em_tex_rgb * emissive_color.rgb * eff_energy * window_lift * em_m * emissive_override_tint * cycle_tint;
        vec3 comp_em = compress_neon_hdr(raw_em, eff_energy);
        em += comp_em;
        float comp_peak = max(comp_em.r, max(comp_em.g, comp_em.b));
        float neon_mask = smoothstep(0.45, 1.05, comp_peak);
        ALBEDO *= mix(1.0, 0.10, neon_mask);
        SPECULAR *= mix(1.0, 0.10, neon_mask);
    }
    if (dot(dynamic_light_emissive, dynamic_light_emissive) > 0.000001) {
        em += dynamic_light_emissive * em_m;
    }
    if (has_rim && rim_energy > 0.001) {
        float fresnel = pow(1.0 - clamp(dot(normalize(NORMAL), normalize(VIEW)), 0.0, 1.0), 3.4);
        em += texture(rim_tex, anim_uv).rgb * fresnel * rim_energy;
    }
    // Gently converge far-distance emissives past 165m toward a balanced 1.35 ceiling so mid-distant
    // background towers stay softly veiled in deep-sea fog while central Art Deco hero windows remain
    // bright and subtly blooming and FogDensity=1.0 extinguishes ultra-far hulls cleanly.
    float frag_dist = length(VERTEX);
    if (frag_dist > 165.0) {
        float far_fade = smoothstep(165.0, 340.0, frag_dist);
        float em_pk = max(em.r, max(em.g, em.b));
        if (em_pk > 0.001) {
            float far_cap = mix(em_pk, min(em_pk, 1.35), far_fade);
            em *= (far_cap / em_pk);
        }
    }
    EMISSION = em;
}

void light() {
    float rawNdotL = dot(NORMAL, LIGHT);
    float cNdotL = max(rawNdotL, 0.0);
    vec2 uv_l = animate_uv(UV);

    if (has_subsurface && subsurface_strength > 0.001) {
        vec3 sss_tex = texture(subsurface_tex, uv_l).rgb;
        float sss_m = has_subsurface_mask ? pick_ch(texture(subsurface_mask_tex, uv_l), subsurface_mask_ch) : 1.0;
        // Purely light-driven wrap diffuse and backlit transmission for organic sea fauna
        // (zero unlit/ambient emission so creatures stay naturally dark in shadow).
        float wrap_ndotl = clamp((rawNdotL + 0.45) / 1.45, 0.0, 1.0);
        vec3 back_dir = normalize(LIGHT + NORMAL * 0.35);
        float back_dot = pow(clamp(dot(VIEW, -back_dir), 0.0, 1.0), 3.0);
        float rim_trans = pow(1.0 - max(dot(NORMAL, VIEW), 0.0), 2.2) * (0.35 + 0.65 * back_dot);
        float sss_term = (wrap_ndotl * 0.35 + back_dot * 0.75 + rim_trans * 0.45) * subsurface_strength * sss_m;
        DIFFUSE_LIGHT += min(vec3(1.4), sss_tex * subsurface_color * sss_term * (1.0 / PI) * ATTENUATION * LIGHT_COLOR);
    }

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

        // Schlick-GGX specular with UE2 SpecularColor and chromatic SpecularColorMap tinting.
        float spec_m = has_spec_mask ? clamp(pick_ch(texture(spec_mask_tex, uv_l), spec_mask_ch) * spec_mask_gain, 0.0, 1.0) : 1.0;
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
        float map_tint_w = 0.0;
        vec3 map_spec_chroma = sample_spec_color_tint(uv_l, map_tint_w);
        vec3 eff_tint_col = specular_tint_strength > 0.001
            ? specular_color_tint * mix(vec3(1.0), map_spec_chroma, map_tint_w)
            : map_spec_chroma;
        float eff_tint_pk = max(eff_tint_col.r, max(eff_tint_col.g, eff_tint_col.b));
        if (eff_tint_pk > 0.001) eff_tint_col /= eff_tint_pk;
        float scalar_tint_w = spec_m * specular_tint_strength;
        float map_eff_w = spec_m * map_tint_w * (base_metallic >= 0.20 ? 0.90 : 0.65);
        float tint_w = clamp(max(scalar_tint_w, map_eff_w), 0.0, 0.95);
        vec3 spec_tint = mix(vec3(1.0), eff_tint_col, tint_w);
        vec3 F0 = mix(vec3(0.08 * mat_spec) * spec_tint, ALBEDO * mix(vec3(1.0), spec_tint, 0.70), METALLIC);
        vec3 F = F0 + (vec3(1.0) - F0) * pow(1.0 - cLdotH, 5.0);
        // Keep colored specular highlights warm even at grazing Fresnel angles when authored tinted.
        vec3 colored_F = mix(F, F * spec_tint, tint_w * 0.85);
        float scalar_boost = mix(1.0, specular_energy_boost, clamp(scalar_tint_w, 0.0, 0.95));
        float map_boost = (base_metallic >= 0.20) ? mix(1.0, 1.48, clamp(map_eff_w, 0.0, 0.95)) : 1.0;
        float boost = max(scalar_boost, map_boost);
        vec3 spec_contrib = D * vis * colored_F * boost;
        // High-gloss colored-specular metals (e.g. embossed bronze/brass doors) include a broad
        // brushed-metal sheen lobe so embossed panels catch interior spotlights without crushing black.
        if (base_metallic >= 0.44 && specular_tint_strength >= 0.5 && specular_energy_boost >= 1.8) {
            float rough_b = clamp(ROUGHNESS * 2.10, 0.52, 0.80);
            float ab = rough_b * rough_b;
            float ab2 = ab * ab;
            float db_denom = cNdotH * cNdotH * (ab2 - 1.0) + 1.0;
            float D_broad = ab2 / (PI * db_denom * db_denom);
            vec3 F_broad = mix(vec3(0.32), specular_color_tint * 0.85, max(METALLIC, 0.40)) * spec_tint;
            spec_contrib += D_broad * 0.58 * F_broad * (0.95 * boost) * (0.50 + 0.50 * spec_m);
        }
        float neon_spec_damp = 1.0;
        if (has_emissive && emissive_energy > 0.001) {
            float em_m_l = has_emissive_mask ? pick_ch(texture(emissive_mask_tex, uv_l), emissive_mask_ch) : 1.0;
            neon_spec_damp = mix(1.0, 0.06, smoothstep(0.10, 0.35, em_m_l));
        }
        SPECULAR_LIGHT += spec_contrib * cNdotL * ATTENUATION * LIGHT_COLOR * SPECULAR_AMOUNT * neon_spec_damp;
    }
}
