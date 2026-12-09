shader_type canvas_item;

uniform sampler2D screen_tex : hint_screen_texture, repeat_disable, filter_linear_mipmap;
uniform float intensity : hint_range(0.0, 1.0) = 0.0;
uniform float wave_height : hint_range(0.0, 1.0) = 0.42;
uniform float time_sec = 0.0;

void fragment() {
    if (intensity <= 0.001) {
        discard;
    }

    float t = TIME + time_sec;
    float edge_wave =
        sin(SCREEN_UV.x * 11.5 + t * 4.4) * 0.024 +
        sin(SCREEN_UV.x * 23.0 - t * 6.8) * 0.011 +
        cos(SCREEN_UV.x * 5.0 + t * 2.1) * 0.016;
    float meniscus_y = 1.0 - wave_height * (0.35 + 0.65 * intensity) + edge_wave;

    float below = smoothstep(meniscus_y - 0.028, meniscus_y + 0.018, SCREEN_UV.y);
    float crest = exp(-pow((SCREEN_UV.y - meniscus_y) / 0.014, 2.0)) * intensity;
    if (below <= 0.001 && crest <= 0.001) {
        discard;
    }

    vec2 ripple = vec2(
        sin(SCREEN_UV.y * 28.0 + t * 5.2 + SCREEN_UV.x * 7.0),
        cos(SCREEN_UV.x * 22.0 - t * 4.6 + SCREEN_UV.y * 9.0)
    );
    vec2 refract_uv = clamp(
        SCREEN_UV + ripple * (0.016 * below + 0.008 * crest) * intensity,
        vec2(0.002),
        vec2(0.998)
    );
    vec3 refracted = texture(screen_tex, refract_uv).rgb;

    vec3 rose_amber = vec3(0.76, 0.34, 0.24);
    vec3 crest_glow = vec3(0.96, 0.64, 0.48);
    vec3 washed = mix(refracted, refracted * vec3(1.08, 0.76, 0.68) + rose_amber * 0.26, below * 0.62 * intensity);
    washed += crest_glow * crest * 0.38;

    float alpha = clamp((below * 0.68 + crest * 0.45) * intensity, 0.0, 0.88);
    COLOR = vec4(washed, alpha);
}
