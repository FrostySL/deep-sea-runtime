shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, unshaded;

uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap, repeat_disable;
uniform sampler2D screen_tex : hint_screen_texture, filter_linear;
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
    float radial = smoothstep(0.48, 0.14, dist);
    vec2 nxy = has_normal_tex
        ? (texture(normal_tex, UV).xy * 2.0 - 1.0)
        : (centered * -2.0);
    float fade = clamp(radial * COLOR.a, 0.0, 1.0);
    // Sample scene luminance only (never stamp opaque screen_tex pixels over transparent flames)
    // so glassy lens droplets glisten over bright fire/lanterns without glowing white against night sky.
    vec3 bg = texture(screen_tex, SCREEN_UV).rgb;
    float scene_luma = clamp(dot(bg, vec3(0.299, 0.587, 0.114)) * 2.4 + 0.06, 0.06, 1.0);
    float rim = smoothstep(0.24, 0.44, dist) * radial;
    vec3 nrm = normalize(vec3(nxy * 0.85, 1.0));
    float spec = pow(max(dot(nrm, normalize(vec3(-0.35, 0.65, 0.70))), 0.0), 18.0) * radial;
    float strength_scale = clamp(distortion_strength / 0.016, 0.5, 1.4);
    vec3 glass_tint = mix(vec3(0.72, 0.84, 0.90), vec3(1.0, 0.96, 0.88), spec);
    ALBEDO = glass_tint * (0.16 * rim + 0.48 * spec) * scene_luma;
    ALPHA = clamp((rim * 0.12 + spec * 0.24 + radial * 0.015) * fade * strength_scale * scene_luma, 0.0, 0.26);
}
