shader_type canvas_item;

uniform sampler2D screen_tex : hint_screen_texture, repeat_disable, filter_linear_mipmap;
uniform float wetness : hint_range(0.0, 1.0) = 0.0;
uniform float time_sec = 0.0;

vec2 hash22(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.xx + p3.yz) * p3.zy);
}

void sample_droplet_layer(
    vec2 aspect_uv,
    float scale,
    float fall_speed,
    float max_density,
    float t,
    float wet,
    inout vec2 out_normal,
    inout float out_mask,
    inout float out_spec
) {
    vec2 grid_uv = aspect_uv * scale;
    vec2 cell_id = floor(grid_uv);
    float col_hash = hash22(vec2(cell_id.x, 17.3)).x;
    float slide = t * fall_speed * (0.60 + 0.80 * col_hash);
    vec2 scrolled = vec2(grid_uv.x, grid_uv.y - slide);
    vec2 id = floor(scrolled);
    vec2 f = fract(scrolled) - 0.5;

    vec2 gate_rnd = hash22(id + vec2(scale * 3.1, scale * 7.7));
    float threshold = 1.0 - max_density * wet;
    if (gate_rnd.x < threshold) {
        return;
    }
    float spawn_gate = smoothstep(threshold, min(1.0, threshold + 0.08), gate_rnd.x);

    vec2 pos_rnd = hash22(id + vec2(scale * 13.7, scale * 5.3));
    float wobble_x = sin(t * (0.9 + pos_rnd.y * 0.8) + pos_rnd.x * 6.2831) * 0.035;
    vec2 center = vec2((pos_rnd.x - 0.5) * 0.48 + wobble_x, (pos_rnd.y - 0.5) * 0.44);
    vec2 d = f - center;
    float dist = length(vec2(d.x, d.y * 0.90));
    float radius = mix(0.036, 0.076, gate_rnd.y) * (0.45 + 0.55 * spawn_gate);

    if (dist < radius) {
        vec2 n = d / max(radius, 0.0001);
        float r_norm = clamp(dist / max(radius, 0.0001), 0.0, 1.0);
        float dome = sqrt(max(0.0, 1.0 - min(1.0, dot(n, n))));
        float mask = smoothstep(radius, radius * 0.42, dist) * spawn_gate;
        float crescent = pow(
            clamp(dot(normalize(vec3(n, dome * 0.40)), normalize(vec3(-0.35, -0.82, 0.45))), 0.0, 1.0),
            24.0
        ) * smoothstep(0.35, 0.88, r_norm);
        out_normal += (-n * (0.012 + 0.006 * (1.0 - dome))) * mask;
        out_mask = max(out_mask, mask);
        out_spec = max(out_spec, crescent * mask * 0.34);
    }
}

void fragment() {
    if (wetness <= 0.001) {
        discard;
    }

    vec2 res = 1.0 / max(SCREEN_PIXEL_SIZE, vec2(0.0001));
    float aspect = res.x / max(res.y, 1.0);
    vec2 aspect_uv = vec2(SCREEN_UV.x * aspect, SCREEN_UV.y);

    vec2 refr_offset = vec2(0.0);
    float mask = 0.0;
    float spec = 0.0;

    sample_droplet_layer(aspect_uv, 8.5, 0.22, 0.18, time_sec, wetness, refr_offset, mask, spec);
    sample_droplet_layer(aspect_uv + vec2(0.41, 0.23), 14.0, 0.14, 0.20, time_sec, wetness, refr_offset, mask, spec);

    if (mask <= 0.001) {
        discard;
    }

    vec2 refr_uv = clamp(SCREEN_UV + refr_offset * wetness, vec2(0.002), vec2(0.998));
    vec3 refracted = texture(screen_tex, refr_uv).rgb;
    float scene_luma = clamp(dot(refracted, vec3(0.299, 0.587, 0.114)) * 2.2 + 0.10, 0.10, 1.0);
    vec3 col = refracted + vec3(0.88, 0.94, 1.0) * (spec * scene_luma * wetness);
    float bead_alpha = clamp(mask * (0.28 + spec * 0.55) * wetness, 0.0, 0.48);
    COLOR = vec4(col, bead_alpha);
}
