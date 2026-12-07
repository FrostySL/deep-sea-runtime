shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, depth_test_disabled, fog_disabled;

uniform sampler2D scene_color : hint_screen_texture, repeat_disable, filter_linear;
uniform sampler2D scene_depth : hint_depth_texture, repeat_disable, filter_nearest;
uniform vec3 blur_depths = vec3(0.0, 3.0, 20.0);
uniform float screen_radius = 0.0;

void vertex() {
    POSITION = vec4(VERTEX.xy, 1.0, 1.0);
}

void fragment() {
    float depth = texture(scene_depth, SCREEN_UV).r;
    #if CURRENT_RENDERER == RENDERER_COMPATIBILITY
    vec4 ndc = vec4(vec3(SCREEN_UV, depth) * 2.0 - 1.0, 1.0);
    #else
    vec4 ndc = vec4(SCREEN_UV * 2.0 - 1.0, depth, 1.0);
    #endif
    vec4 view_position = INV_PROJECTION_MATRIX * ndc;
    float distance_m = -view_position.z / view_position.w;
    // The underwater effect authors its near depth beyond the focal depth: no near blur then.
    float near_blur = blur_depths.x < blur_depths.y
        ? clamp((blur_depths.y - distance_m) / (blur_depths.y - blur_depths.x), 0.0, 1.0) : 0.0;
    float far_blur = clamp((distance_m - blur_depths.y) / (blur_depths.z - blur_depths.y), 0.0, 1.0);
    float radius = screen_radius * (near_blur + far_blur);
    if (radius < 0.00001) {
        discard;
    }

    vec3 color = texture(scene_color, SCREEN_UV).rgb * 2.0;
    for (int i = 0; i < 8; i++) {
        float angle = (float(i) + 0.5) * TAU / 8.0;
        color += texture(scene_color, SCREEN_UV + vec2(cos(angle), sin(angle)) * radius).rgb;
    }
    ALBEDO = color * 0.1;
}
