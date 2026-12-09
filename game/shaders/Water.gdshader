shader_type spatial;
render_mode cull_disabled, blend_mix, depth_draw_never, diffuse_burley, specular_schlick_ggx;

uniform sampler2D screen_tex : hint_screen_texture, repeat_disable, filter_linear_mipmap;
uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D opacity_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform bool has_albedo = false;
uniform bool has_opacity = false;
uniform int opacity_ch = 0;
uniform bool has_normal = false;
uniform bool normal_is_dxt5n = false;
uniform bool is_ocean_surface = false;
uniform bool is_textured_foam = false;
uniform bool is_underwater_underside = false;
uniform vec2 uv_pan_speed = vec2(0.0, 0.0);
uniform vec4 water_color : source_color = vec4(0.006, 0.014, 0.018, 0.86);
uniform vec4 deep_color : source_color = vec4(0.002, 0.006, 0.009, 0.96);
uniform float roughness_value : hint_range(0.02, 0.6) = 0.065;
uniform float metallic_value : hint_range(0.0, 1.0) = 0.06;
uniform float specular_value : hint_range(0.0, 1.0) = 0.88;
uniform float normal_strength : hint_range(0.0, 2.0) = 0.85;
uniform float wave_speed : hint_range(0.0, 2.0) = 0.055;
uniform float uv_scale : hint_range(0.1, 8.0) = 1.8;

float sample_channel(vec4 s, int ch) {
    if (ch == 1) return s.r;
    if (ch == 2) return s.g;
    if (ch == 3) return s.b;
    if (ch == 4) return max(s.r, max(s.g, s.b));
    return s.a;
}

vec3 unpack_water_normal(vec4 raw) {
    if (normal_is_dxt5n) {
        vec2 n_xy = vec2(raw.a, 1.0 - raw.g);
        vec2 n_s = n_xy * 2.0 - 1.0;
        float n_z = sqrt(max(0.0, 1.0 - clamp(dot(n_s, n_s), 0.0, 1.0)));
        return vec3(n_xy, n_z * 0.5 + 0.5);
    }
    return vec3(raw.r, 1.0 - raw.g, raw.b);
}

vec3 sample_water_normal(vec2 uv) {
    return unpack_water_normal(texture(normal_tex, uv));
}

vec3 sample_water_normal_lod(vec2 uv, float lod) {
    return unpack_water_normal(textureLod(normal_tex, uv, lod));
}

void fragment() {
    vec2 pan = length(uv_pan_speed) > 0.0005 ? uv_pan_speed : vec2(wave_speed, wave_speed * 0.62);

    if (is_textured_foam) {
        vec2 uv_a = UV * 1.15 + TIME * pan;
        vec2 uv_rot = vec2(UV.x * 0.82 - UV.y * 0.57, UV.x * 0.57 + UV.y * 0.82);
        vec2 uv_b = uv_rot * 1.62 + TIME * (pan * 0.76) + vec2(0.31, 0.19);
        vec3 alb_a = has_albedo ? texture(albedo_tex, uv_a).rgb : vec3(1.0);
        vec3 alb_b = has_albedo ? texture(albedo_tex, uv_b).rgb : vec3(1.0);
        float op_a = has_opacity
            ? sample_channel(texture(opacity_tex, uv_a), opacity_ch)
            : (has_albedo ? max(alb_a.r, max(alb_a.g, alb_a.b)) : 0.75);
        float op_b = has_opacity
            ? sample_channel(texture(opacity_tex, uv_b), opacity_ch)
            : (has_albedo ? max(alb_b.r, max(alb_b.g, alb_b.b)) : 0.75);
        float alb_luma = max(alb_a.r, max(alb_a.g, alb_a.b)) * 0.60 + max(alb_b.r, max(alb_b.g, alb_b.b)) * 0.40;

        float combined_op = clamp((op_a * 0.56 + op_b * 0.46) * mix(0.60, 1.12, alb_luma), 0.0, 1.0);
        float soft_op = smoothstep(0.16, 0.92, combined_op);
        vec3 tint = max(water_color.rgb, vec3(0.16, 0.32, 0.30));
        vec3 foam = mix(alb_a, alb_b, 0.48) * tint;

        ALBEDO = foam;
        EMISSION = foam * vec3(0.46, 0.64, 0.60) * (0.26 + soft_op * 0.44);
        if (has_normal) {
            NORMAL_MAP = sample_water_normal(uv_a);
            NORMAL_MAP_DEPTH = normal_strength * 0.45;
        }
        ROUGHNESS = 0.52;
        METALLIC = 0.0;
        SPECULAR = 0.25;
        ALPHA = clamp(soft_op * max(water_color.a * 0.85, 0.58), 0.0, 0.74);
    } else if (is_underwater_underside) {
        // Sample mip-filtered broad rolling swells from the ocean normal map so the underside
        // of the ocean refracts overhead fire & moonlight through smooth organic undulations
        // rather than noisy high-frequency surface capillary glitter.
        vec2 r1 = UV * 0.20 + TIME * pan * 0.55;
        vec2 u2 = vec2(UV.x * 0.766 - UV.y * 0.643, UV.x * 0.643 + UV.y * 0.766);
        vec2 r2 = u2 * 0.34 + TIME * vec2(-pan.y * 0.48, pan.x * 0.52) + vec2(0.37, 0.21);

        vec2 wave_d = vec2(0.0);
        vec3 n_blend = vec3(0.5, 0.5, 1.0);
        if (has_normal) {
            vec3 n1 = sample_water_normal_lod(r1, 2.8);
            vec3 n2 = sample_water_normal_lod(r2, 3.3);
            wave_d = ((n1.xy * 2.0 - 1.0) * 0.60 + (n2.xy * 2.0 - 1.0) * 0.40) * 0.52;
            n_blend = normalize(vec3(wave_d, 1.0)) * 0.5 + 0.5;
        } else {
            float t = TIME * 1.2;
            wave_d = vec2(
                cos(r1.x * 8.0 + t) * 0.14 + sin(r2.y * 13.0 - t * 1.2) * 0.10,
                sin(r1.y * 9.0 - t * 1.1) * 0.14 + cos(r2.x * 15.0 + t * 1.5) * 0.08
            );
            n_blend = normalize(vec3(wave_d, 1.0)) * 0.5 + 0.5;
        }

        // Snell's window looking upward from beneath the ocean surface: oblique angles reflect
        // dark murky deep water (total internal reflection); overhead zenith refracts & blurs
        // surface fire and moonlight through organic rolling ocean swells.
        float ndotv = clamp(abs(dot(normalize(NORMAL), normalize(VIEW))), 0.0, 1.0);
        float snell = smoothstep(0.36, 0.85, ndotv);

        vec2 refr_uv = clamp(SCREEN_UV + wave_d * 0.12, vec2(0.008), vec2(0.992));
        vec2 refr_uv2 = clamp(SCREEN_UV - vec2(wave_d.y, -wave_d.x) * 0.075, vec2(0.008), vec2(0.992));
        float blur = 0.026;
        vec3 s0 = textureLod(screen_tex, refr_uv, 2.8).rgb;
        vec3 s1 = textureLod(screen_tex, clamp(refr_uv + vec2( blur,  blur * 0.8), vec2(0.008), vec2(0.992)), 3.6).rgb;
        vec3 s2 = textureLod(screen_tex, clamp(refr_uv + vec2(-blur,  blur * 0.8), vec2(0.008), vec2(0.992)), 3.6).rgb;
        vec3 s3 = textureLod(screen_tex, clamp(refr_uv + vec2( blur, -blur * 0.8), vec2(0.008), vec2(0.992)), 3.6).rgb;
        vec3 s4 = textureLod(screen_tex, clamp(refr_uv2, vec2(0.008), vec2(0.992)), 4.0).rgb;
        vec3 refracted_sky = (s0 * 0.34 + (s1 + s2 + s3) * 0.16 + s4 * 0.18) * vec3(0.28, 0.48, 0.44);

        vec3 tir_deep = vec3(0.005, 0.015, 0.013);
        float wave_mag = length(wave_d);
        float crest = smoothstep(0.08, 0.42, wave_mag);
        float caustic = pow(clamp(0.5 + 0.5 * (wave_d.x * 1.8 - wave_d.y * 1.4), 0.0, 1.0), 2.8);
        vec3 ripple_glow = vec3(0.012, 0.036, 0.030) * crest + vec3(0.022, 0.056, 0.044) * caustic * snell;
        vec3 surface_col = mix(tir_deep, refracted_sky + ripple_glow, snell * (0.42 + 0.58 * crest));
        surface_col += vec3(0.010, 0.030, 0.025) * crest * (0.18 + snell * 0.42);

        float breach_fade = smoothstep(0.12, 0.75, length(VERTEX));
        ALBEDO = tir_deep;
        EMISSION = surface_col;
        NORMAL_MAP = n_blend;
        NORMAL_MAP_DEPTH = normal_strength * 0.38;
        ROUGHNESS = 0.24;
        METALLIC = 0.02;
        SPECULAR = 0.42;
        // High opacity ensures above-water sky & moon are broken up by the refracted mip-blurred
        // ocean wave swells while allowing bright overhead fire to shimmer through wave crests.
        float wave_alpha = mix(0.97, 0.86, snell * (0.38 + 0.62 * crest));
        ALPHA = wave_alpha * breach_fade;
    } else {
        vec2 uv1 = UV * uv_scale + vec2(TIME * wave_speed, TIME * wave_speed * 0.62);
        vec2 uv2 = UV * (uv_scale * 1.47) + vec2(-TIME * wave_speed * 0.78, TIME * wave_speed * 0.43);
        vec2 uv3 = UV * (uv_scale * 2.83) + vec2(TIME * wave_speed * 1.18, -TIME * wave_speed * 0.91);

        vec3 n_blend = vec3(0.5, 0.5, 1.0);
        if (has_normal) {
            vec3 n1 = sample_water_normal(uv1);
            vec3 n2 = sample_water_normal(uv2);
            vec3 n3 = sample_water_normal(uv3);
            vec2 d1 = n1.xy * 2.0 - 1.0;
            vec2 d2 = n2.xy * 2.0 - 1.0;
            vec2 d3 = n3.xy * 2.0 - 1.0;
            vec3 combined = normalize(vec3(d1 * 0.55 + d2 * 0.38 + d3 * 0.25, 1.0));
            n_blend = combined * 0.5 + 0.5;
        } else {
            float t = TIME * (0.85 + wave_speed * 6.0);
            float p1 = uv1.x * 13.0 + uv1.y * 5.0 + t * 1.35;
            float p2 = uv2.x * 17.0 - uv2.y * 11.0 - t * 1.75;
            float p3 = uv3.x * 29.0 + uv3.y * 23.0 + t * 2.40;
            float p4 = uv3.x * -37.0 + uv3.y * 31.0 - t * 2.95;

            float dx = cos(p1) * 0.095 + cos(p2) * 0.070 + cos(p3) * 0.042 - cos(p4) * 0.028;
            float dz = sin(p1) * 0.085 - sin(p2) * 0.068 + sin(p3) * 0.038 + sin(p4) * 0.026;
            n_blend = normalize(vec3(dx, dz, 1.0)) * 0.5 + 0.5;
        }

        float op_mask = 1.0;
        if (has_opacity) {
            vec2 op_uv = UV + TIME * uv_pan_speed;
            op_mask = sample_channel(texture(opacity_tex, op_uv), opacity_ch);
        }

        // Smoothly fade flat unmasked basin sheets right next to the camera so enclosed vehicles
        // rising through water never slice a flat water sheet through the cabin.
        float cam_dist = length(VERTEX);
        float near_fade = has_opacity ? 1.0 : smoothstep(1.6, 3.8, cam_dist);

        float fresnel = pow(1.0 - clamp(abs(dot(normalize(NORMAL), normalize(VIEW))), 0.0, 1.0), 5.0);
        vec3 shallow_cap = is_ocean_surface ? vec3(0.006, 0.014, 0.018) : vec3(0.018, 0.046, 0.054);
        vec3 base_tint = clamp(water_color.rgb * 0.24, deep_color.rgb, shallow_cap);
        vec3 col = mix(deep_color.rgb, base_tint, clamp(fresnel * 0.85 + 0.10, 0.0, 1.0));

        ALBEDO = col;
        NORMAL_MAP = n_blend;
        NORMAL_MAP_DEPTH = is_ocean_surface ? normal_strength * 1.15 : normal_strength;
        ROUGHNESS = is_ocean_surface ? min(roughness_value, 0.055) : roughness_value;
        METALLIC = metallic_value;
        SPECULAR = specular_value;
        ALPHA = clamp(mix(max(water_color.a, 0.78), 0.96, fresnel), 0.45, 0.96) * op_mask * near_fade;
    }
}
