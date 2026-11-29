shader_type spatial;
render_mode unshaded, cull_disabled, blend_add, depth_draw_never;

uniform sampler2D beam_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D depth_tex : hint_depth_texture, filter_linear;
uniform bool has_beam_tex = false;
uniform vec4 beam_color : source_color = vec4(0.35, 0.78, 0.72, 1.0);
uniform float beam_energy : hint_range(0.0, 4.0) = 0.45;
uniform float soft_depth : hint_range(0.05, 4.0) = 0.85;

void fragment() {
    float tex_mask = has_beam_tex ? texture(beam_tex, UV).r : 1.0;
    float edge_fade = pow(clamp(abs(dot(normalize(NORMAL), normalize(VIEW))), 0.0, 1.0), 1.4);

    // Subtle dust shimmer
    float dust = 0.88 + 0.12 * sin(UV.y * 16.0 - TIME * 0.65 + UV.x * 6.0);

    // Soft depth intersection so beams never show harsh polygon cuts
    float scene_depth_raw = texture(depth_tex, SCREEN_UV).r;
    vec4 scene_ndc = vec4(SCREEN_UV * 2.0 - 1.0, scene_depth_raw, 1.0);
    vec4 scene_view = INV_PROJECTION_MATRIX * scene_ndc;
    float scene_z = -scene_view.z / scene_view.w;
    float frag_z = -VERTEX.z;
    float depth_fade = clamp((scene_z - frag_z) / soft_depth, 0.0, 1.0);

    float intensity = tex_mask * edge_fade * depth_fade * dust * beam_energy;
    ALBEDO = beam_color.rgb * intensity;
    ALPHA = clamp(intensity, 0.0, 1.0);
}
