shader_type spatial;
render_mode blend_add, depth_draw_never, unshaded, cull_back, fog_disabled;

uniform sampler2D slide_tex : source_color, filter_linear_mipmap;
uniform bool has_slide_tex = false;
uniform sampler2D mask_tex : filter_linear_mipmap;
uniform bool has_mask_tex = false;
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
    float lamp = clamp(lamp_on, 0.0, 1.0);
    if (lamp <= 0.001) {
        ALBEDO = vec3(0.0);
        ALPHA = 1.0;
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

        // Authentic EmissiveMask (e.g. IntroSlide00 rounded 4:3 projector gate) when provided by package material.
        // Threshold the DXT1 compression floor (~0.04) cleanly to 0.0 so additive projection adds
        // exact zero outside the gate onto the continuous cloth screen (zero top/bottom quad edge seam).
        vec2 d = max(abs(UV - vec2(0.5)) - vec2(0.38), vec2(0.0));
        float fallback_gate = 1.0 - smoothstep(0.03, 0.10, length(d));
        float raw_mask = has_mask_tex ? texture(mask_tex, UV).r : fallback_gate;
        float frame_mask = has_mask_tex ? smoothstep(0.10, 0.94, raw_mask) : fallback_gate;

        vec3 src = has_slide_tex ? texture(slide_tex, UV).rgb : vec3(0.86, 0.80, 0.68);
        float luma = dot(src, vec3(0.299, 0.587, 0.114));
        vec3 sepia = vec3(1.00, 0.94, 0.78) * pow(clamp(luma, 0.0, 1.0), 1.06);
        vec3 graded = mix(sepia, src * vec3(1.00, 0.96, 0.86), 0.50);

        // ~20 Hz projector bulb flicker (+/- 4%)
        float flicker = 1.0 + sin(t * 125.6637) * 0.025 + sin(t * 62.8318 + 1.3) * 0.015;

        // Subtle frame-stepped celluloid dust specks and hairline scratches
        float frame_idx = floor(t * 16.0);
        float scratch_x = hash21(vec2(frame_idx, 3.7));
        float scratch_gate = step(0.65, hash21(vec2(frame_idx, 11.3)));
        float scratch = smoothstep(0.0020, 0.0, abs(UV.x - scratch_x)) * scratch_gate * 0.12;

        vec2 dust_cell = floor(UV * vec2(18.0, 12.0));
        float dust_rnd = hash21(dust_cell + vec2(frame_idx * 1.7, frame_idx * 4.3));
        vec2 dust_f = fract(UV * vec2(18.0, 12.0)) - 0.5;
        float dust = step(0.986, dust_rnd) * smoothstep(0.16, 0.04, length(dust_f)) * 0.18;

        vec3 projected = graded * flicker;
        projected = max(projected - vec3(dust), vec3(0.0)) + vec3(0.92, 0.86, 0.74) * scratch;
        projected = mix(projected, vec3(1.0, 0.96, 0.88) * 1.10, clamp(flash_white, 0.0, 1.0));

        // Additive 35mm slide projection (matching UE2 OB_Add IntroSlide shaders) onto the continuous
        // opaque pull-down cloth screen behind it guarantees zero horizontal cutoff seam.
        float vis = clamp(frame_mask * gate_mask, 0.0, 1.0);
        ALBEDO = projected * vis * lamp;
        ALPHA = 1.0;
    }
}
