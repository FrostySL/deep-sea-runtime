shader_type canvas_item;

uniform sampler2D screen_tex : hint_screen_texture, repeat_disable, filter_linear_mipmap;
uniform float submersion : hint_range(0.0, 1.0) = 0.0;
uniform float time_sec = 0.0;
uniform vec3 water_tint = vec3(0.068, 0.145, 0.118);

void fragment() {
    if (submersion <= 0.001) {
        discard;
    }

    float t = TIME + time_sec;
    vec2 uv = SCREEN_UV;
    vec2 wave = vec2(
        sin(uv.y * 15.0 + t * 2.1 + uv.x * 4.5) * 0.65 + sin(uv.y * 31.0 - t * 3.4) * 0.35,
        cos(uv.x * 13.0 - t * 1.8 + uv.y * 5.0) * 0.65 + cos(uv.x * 27.0 + t * 2.9) * 0.35
    );
    vec2 warped_uv = clamp(uv + wave * (0.0048 * submersion), vec2(0.002), vec2(0.998));

    // Soft underwater optical scattering (UnderWaterDOF-style blur + subtle depth haze).
    float blur_r = 0.0028 * submersion;
    vec3 c0 = texture(screen_tex, warped_uv).rgb;
    vec3 c1 = texture(screen_tex, clamp(warped_uv + vec2( blur_r,  blur_r * 0.7), vec2(0.002), vec2(0.998))).rgb;
    vec3 c2 = texture(screen_tex, clamp(warped_uv + vec2(-blur_r,  blur_r * 0.7), vec2(0.002), vec2(0.998))).rgb;
    vec3 c3 = texture(screen_tex, clamp(warped_uv + vec2( blur_r, -blur_r * 0.7), vec2(0.002), vec2(0.998))).rgb;
    vec3 c4 = texture(screen_tex, clamp(warped_uv + vec2(-blur_r, -blur_r * 0.7), vec2(0.002), vec2(0.998))).rgb;
    vec3 scene = c0 * 0.44 + (c1 + c2 + c3 + c4) * 0.14;

    // Preserve underwater highlights (bubbles, fuselage lights, surface shimmer) while grading
    // darker areas toward murky North-Atlantic olive-teal instead of flat pitch black.
    vec3 graded = scene * mix(vec3(1.0), vec3(0.84, 1.04, 0.96), submersion * 0.70);
    float lum = dot(graded, vec3(0.2126, 0.7152, 0.0722));
    float dark_veil = clamp(1.0 - lum * 3.2, 0.0, 1.0);
    graded += water_tint * (0.36 * dark_veil + 0.08) * submersion;

    // Gentle deep-water peripheral vignette.
    vec2 centered = (uv - vec2(0.5)) * vec2(1.15, 1.0);
    float vig = smoothstep(0.32, 0.92, length(centered));
    graded = mix(graded, graded * vec3(0.56, 0.72, 0.66) + water_tint * 0.16, vig * 0.58 * submersion);

    COLOR = vec4(graded, 1.0);
}
