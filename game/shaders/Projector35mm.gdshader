shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;

uniform sampler2D slide_tex : source_color, filter_linear_mipmap;
uniform bool has_slide_tex = false;
uniform float lamp_on : hint_range(0.0, 1.0) = 0.0;
uniform float shutter_open : hint_range(0.0, 1.0) = 0.0;
uniform float flash_white : hint_range(0.0, 1.0) = 0.0;
uniform float time_sec = 0.0;
uniform bool invert_v = false;

float hash21(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

void fragment() {
    vec3 dark_canvas = vec3(0.03, 0.03, 0.035);
    float lamp = clamp(lamp_on, 0.0, 1.0);

    if (lamp <= 0.001) {
        ALBEDO = dark_canvas;
        ROUGHNESS = 0.88;
        SPECULAR = 0.12;
        EMISSION = vec3(0.0);
    } else {
        float t = TIME + time_sec;
        float v = invert_v ? (1.0 - UV.y) : UV.y;

        float gate_mask;
        if (shutter_open <= 0.001) {
            gate_mask = 0.0;
        } else if (shutter_open >= 0.999) {
            gate_mask = 1.0;
        } else {
            float gate_edge = 1.0 - shutter_open;
            gate_mask = smoothstep(gate_edge - 0.012, gate_edge + 0.012, v);
        }

        vec3 src = has_slide_tex ? texture(slide_tex, UV).rgb : vec3(0.86, 0.78, 0.62);
        float luma = dot(src, vec3(0.299, 0.587, 0.114));
        vec3 sepia = mix(vec3(0.10, 0.055, 0.025), vec3(1.04, 0.84, 0.56), pow(clamp(luma, 0.0, 1.0), 0.92));
        vec3 graded = mix(sepia, src * vec3(1.05, 0.90, 0.68), 0.28);

        // ~20 Hz projector bulb flicker (+/- 4%)
        float flicker = 1.0 + sin(t * 125.6637) * 0.025 + sin(t * 62.8318 + 1.3) * 0.015;

        // Subtle frame-stepped celluloid dust specks and hairline scratches
        float frame_idx = floor(t * 16.0);
        float scratch_x = hash21(vec2(frame_idx, 3.7));
        float scratch_gate = step(0.65, hash21(vec2(frame_idx, 11.3)));
        float scratch = smoothstep(0.0020, 0.0, abs(UV.x - scratch_x)) * scratch_gate * 0.16;

        vec2 dust_cell = floor(UV * vec2(18.0, 12.0));
        float dust_rnd = hash21(dust_cell + vec2(frame_idx * 1.7, frame_idx * 4.3));
        vec2 dust_f = fract(UV * vec2(18.0, 12.0)) - 0.5;
        float dust = step(0.986, dust_rnd) * smoothstep(0.16, 0.04, length(dust_f)) * 0.22;

        // Soft rounded projector gate vignette + faint warm bloom border
        vec2 d = max(abs(UV - vec2(0.5)) - vec2(0.38), vec2(0.0));
        float corner = length(d);
        float gate_vignette = 1.0 - smoothstep(0.04, 0.13, corner);
        float border_bloom = smoothstep(0.02, 0.075, corner) * (1.0 - smoothstep(0.075, 0.145, corner));

        vec3 projected = graded * flicker * gate_vignette;
        projected = max(projected - vec3(dust), vec3(0.0)) + vec3(0.95, 0.80, 0.56) * (scratch + border_bloom * 0.18);
        projected = mix(projected, vec3(1.0, 0.96, 0.88) * 1.35, clamp(flash_white, 0.0, 1.0));

        vec3 lit_col = mix(dark_canvas, projected, gate_mask * lamp);
        ALBEDO = lit_col;
        ROUGHNESS = 0.72;
        SPECULAR = 0.14;
        EMISSION = projected * (1.45 * gate_mask * lamp);
    }
}
