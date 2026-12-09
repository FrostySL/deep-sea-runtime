shader_type spatial;
render_mode cull_disabled, blend_mix, depth_draw_never, unshaded;

uniform sampler2D screen_tex : hint_screen_texture, filter_linear_mipmap;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap, repeat_enable;
uniform sampler2D opacity_tex : filter_linear_mipmap, repeat_enable;

uniform bool has_normal = false;
uniform bool normal_is_dxt5n = false;
uniform bool has_opacity = false;
uniform int opacity_ch = 1;
uniform float distortion_scale = 0.014;
uniform float scroll_speed = 0.12;

float pick_ch(vec4 c, int ch) {
    if (ch == 0) return c.a;
    if (ch == 1) return c.r;
    if (ch == 2) return c.g;
    return c.b;
}

void fragment() {
    vec2 uv = UV + vec2(TIME * scroll_speed, TIME * scroll_speed * 0.45);
    float op = has_opacity ? pick_ch(texture(opacity_tex, uv), opacity_ch) : 0.35;
    vec2 n_xy = vec2(0.0);
    if (has_normal) {
        vec4 raw = texture(normal_tex, uv);
        vec2 xy = normal_is_dxt5n ? vec2(raw.a, 1.0 - raw.g) : vec2(raw.r, 1.0 - raw.g);
        n_xy = xy * 2.0 - 1.0;
    }

    // Pure screen-space refraction (no white diffuse bar!) for BioShock SurfaceTension / HeatDistortion shaders.
    vec2 refracted_uv = clamp(SCREEN_UV + n_xy * distortion_scale * op, vec2(0.002), vec2(0.998));
    vec3 behind = texture(screen_tex, refracted_uv).rgb;
    ALBEDO = behind * vec3(0.94, 1.0, 1.01);
    ALPHA = clamp(op * 0.55, 0.0, 0.55);
}
