shader_type spatial;
render_mode unshaded, cull_disabled, blend_add, depth_draw_never;

uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D opacity_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform bool has_albedo = false;
uniform bool has_opacity = false;
uniform int opacity_ch = 0;
uniform vec4 diffuse_color : source_color = vec4(1.0);
uniform float energy = 0.55;
uniform bool particle_translucent_rgb = false;

float pick_ch(vec4 c, int ch) {
    if (ch == 0) return c.a;
    if (ch == 1) return c.r;
    if (ch == 2) return c.g;
    return c.b;
}

void fragment() {
    vec4 alb = has_albedo ? texture(albedo_tex, UV) : vec4(1.0);
    if (particle_translucent_rgb) {
        ALBEDO = alb.rgb * diffuse_color.rgb * COLOR.rgb;
        ALPHA = 1.0;
    } else {
        float op = has_opacity ? pick_ch(texture(opacity_tex, UV), opacity_ch) : alb.a;
        ALBEDO = alb.rgb * diffuse_color.rgb * energy * op;
        ALPHA = clamp(op * energy, 0.0, 1.0);
    }
}
