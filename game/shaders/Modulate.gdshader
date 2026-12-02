shader_type spatial;
render_mode unshaded, blend_mul, cull_disabled, depth_draw_never, fog_disabled;

uniform sampler2D albedo_tex : source_color, hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform vec4 diffuse_color : source_color = vec4(1.0);
uniform bool missing_albedo = false;
uniform bool two_sided = false;

void fragment() {
    if (missing_albedo || (!two_sided && !FRONT_FACING)) {
        discard;
    }
    // A modulating decal leaves the destination unchanged at half intensity in linear space.
    ALBEDO = 2.0 * texture(albedo_tex, UV).rgb * diffuse_color.rgb;
    ALPHA = 1.0;
}
