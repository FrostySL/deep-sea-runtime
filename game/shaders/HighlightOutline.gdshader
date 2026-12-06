shader_type spatial;
render_mode unshaded, cull_back, blend_add, depth_draw_never, fog_disabled;

uniform vec4 outline_color : source_color = vec4(1.0, 0.82, 0.38, 1.0);
uniform float highlight_intensity : hint_range(0.0, 4.0) = 1.0;
uniform float rim_power : hint_range(0.5, 8.0) = 2.6;

void fragment() {
    if (highlight_intensity <= 0.001) {
        discard;
    }

    float ndotv = clamp(dot(normalize(NORMAL), normalize(VIEW)), 0.0, 1.0);
    float fresnel = pow(1.0 - ndotv, rim_power);
    float rim = smoothstep(0.05, 0.92, fresnel);

    ALBEDO = outline_color.rgb * highlight_intensity;
    ALPHA = clamp(rim * outline_color.a, 0.0, 1.0);
}
