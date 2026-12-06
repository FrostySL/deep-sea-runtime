shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, unshaded;

uniform sampler2D screen_texture : hint_screen_texture, repeat_disable, filter_linear_mipmap;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap, repeat_disable;
uniform bool has_normal_tex = false;
uniform float distortion_strength = 0.016;
uniform int particles_anim_h_frames = 1;
uniform int particles_anim_v_frames = 1;
uniform bool particles_anim_loop = false;
varying vec2 local_uv;

void vertex() {
    local_uv = UV;
    mat4 mat_world = mat4(
        normalize(INV_VIEW_MATRIX[0]),
        normalize(INV_VIEW_MATRIX[1]),
        normalize(INV_VIEW_MATRIX[2]),
        MODEL_MATRIX[3]);
    mat_world = mat_world * mat4(
        vec4(cos(INSTANCE_CUSTOM.x), -sin(INSTANCE_CUSTOM.x), 0.0, 0.0),
        vec4(sin(INSTANCE_CUSTOM.x),  cos(INSTANCE_CUSTOM.x), 0.0, 0.0),
        vec4(0.0, 0.0, 1.0, 0.0),
        vec4(0.0, 0.0, 0.0, 1.0));
    MODELVIEW_MATRIX = VIEW_MATRIX * mat_world;
    MODELVIEW_MATRIX = MODELVIEW_MATRIX * mat4(
        vec4(length(MODEL_MATRIX[0].xyz), 0.0, 0.0, 0.0),
        vec4(0.0, length(MODEL_MATRIX[1].xyz), 0.0, 0.0),
        vec4(0.0, 0.0, length(MODEL_MATRIX[2].xyz), 0.0),
        vec4(0.0, 0.0, 0.0, 1.0));

    float h_frames = max(1.0, float(particles_anim_h_frames));
    float v_frames = max(1.0, float(particles_anim_v_frames));
    float total_frames = h_frames * v_frames;
    if (total_frames > 1.5) {
        float frame = floor(total_frames * INSTANCE_CUSTOM.z);
        frame = particles_anim_loop ? mod(frame, total_frames) : clamp(frame, 0.0, total_frames - 1.0);
        float col = mod(frame, h_frames);
        float row = floor(frame / h_frames);
        UV = (UV + vec2(col, row)) / vec2(h_frames, v_frames);
    }
}

void fragment() {
    vec2 centered = local_uv - vec2(0.5);
    float dist = length(centered);
    float radial = smoothstep(0.5, 0.14, dist);
    vec2 nxy = has_normal_tex
        ? (texture(normal_tex, UV).xy * 2.0 - 1.0)
        : (centered * -2.0);
    float fade = clamp(radial * COLOR.a, 0.0, 1.0);
    vec2 refracted_uv = clamp(SCREEN_UV + nxy * distortion_strength * fade, vec2(0.001), vec2(0.999));
    vec3 refracted = texture(screen_texture, refracted_uv).rgb;
    float rim = smoothstep(0.22, 0.44, dist) * radial * 0.18;
    ALBEDO = refracted + vec3(0.75, 0.85, 0.92) * rim;
    ALPHA = fade * 0.85;
}
