shader_type spatial;
render_mode unshaded, cull_disabled, blend_add, depth_draw_never, fog_disabled;

uniform sampler2D beam_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D dust_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D depth_tex : hint_depth_texture, filter_linear;
uniform bool has_beam_tex = false;
uniform bool has_dust_tex = false;
uniform bool is_static_card = false;
uniform bool is_cone_beam = false;
uniform vec4 beam_color : source_color = vec4(0.35, 0.78, 0.72, 1.0);
uniform float beam_energy : hint_range(0.0, 4.0) = 0.45;
uniform float soft_depth : hint_range(0.05, 4.0) = 0.85;
uniform float near_clip_fade : hint_range(0.0, 16.0) = 0.0;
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

void fragment() {
    vec2 anim_uv = animate_uv(UV);
    // FalloffMap anchors the beam silhouette in static UV space when DustMap scrolls independently;
    // beams without a DustMap still animate FalloffMap via their authored UV animator.
    float raw_mask = has_beam_tex ? texture(beam_tex, has_dust_tex ? UV : anim_uv).r : 1.0;
    // Threshold DXT1 dark-edge compression floor (~0.04) cleanly to 0.0 so large flat additive
    // mist cards never show hard geometric quad edges against deep-sea vista fog.
    float tex_mask = has_beam_tex ? smoothstep(0.06, 0.95, raw_mask) : 1.0;
    if (is_static_card && !is_cone_beam) {
        float uv_edge = smoothstep(0.0, 0.14, UV.x) * smoothstep(1.0, 0.86, UV.x) *
                        smoothstep(0.0, 0.12, UV.y) * smoothstep(1.0, 0.88, UV.y);
        tex_mask *= uv_edge;
    }
    float edge_exp = is_static_card ? 0.72 : (is_cone_beam ? 0.85 : 1.25);
    float edge_fade = pow(clamp(abs(dot(normalize(NORMAL), normalize(VIEW))), 0.0, 1.0), edge_exp);

    // Authored scrolling DustMap when present; otherwise subtle atmospheric shimmer.
    float dust = 1.0;
    if (has_dust_tex) {
        float dust_sample = dot(texture(dust_tex, anim_uv).rgb, vec3(0.299, 0.587, 0.114));
        dust = mix(0.45, 1.35, smoothstep(0.04, 0.92, dust_sample));
    } else {
        dust = 0.90 + 0.10 * sin(anim_uv.y * 14.0 - TIME * 0.65 + anim_uv.x * 5.0);
    }

    // Soft depth intersection and authored NearClipFadeDistance so beams never hard-clip geometry or camera.
    float frag_z = -VERTEX.z;
    float near_fade = near_clip_fade > 0.01 ? smoothstep(0.0, near_clip_fade, frag_z) : 1.0;
    float depth_fade = 1.0;
    float scene_depth_raw = texture(depth_tex, SCREEN_UV).r;
    if (scene_depth_raw > 0.00001) {
        vec4 scene_ndc = vec4(SCREEN_UV * 2.0 - 1.0, scene_depth_raw, 1.0);
        vec4 scene_view = INV_PROJECTION_MATRIX * scene_ndc;
        float scene_z = -scene_view.z / scene_view.w;
        depth_fade = clamp((scene_z - frag_z) / soft_depth, 0.0, 1.0);
    }

    vec3 cycle_tint = color_cycle_freq > 0.0001
        ? mix(color_cycle_a.rgb, color_cycle_b.rgb, 0.5 + 0.5 * sin(TIME * color_cycle_freq * 6.2831853))
        : vec3(1.0);
    float intensity = tex_mask * edge_fade * depth_fade * near_fade * dust * beam_energy;
    ALBEDO = beam_color.rgb * cycle_tint * intensity;
    ALPHA = clamp(intensity, 0.0, 1.0);
}
