shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, diffuse_lambert_wrap, specular_schlick_ggx;

uniform sampler2D albedo_tex : source_color, filter_linear_mipmap, repeat_disable;
uniform sampler2D opacity_tex : filter_linear_mipmap, repeat_disable;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap, repeat_disable;
uniform bool has_albedo_tex = true;
uniform bool has_opacity_tex = false;
uniform bool has_normal_tex = false;
uniform int opacity_channel = 0;
uniform vec4 material_tint : source_color = vec4(1.0);
uniform int particles_anim_h_frames = 1;
uniform int particles_anim_v_frames = 1;
uniform bool particles_anim_loop = false;
uniform bool use_projection_normal = false;
uniform vec3 projection_normal = vec3(0.0, 1.0, 0.0);
varying vec2 tile_local_uv;

void vertex() {
    tile_local_uv = UV;
    mat4 mat_world;
    if (use_projection_normal) {
        vec3 n = normalize(length(projection_normal) > 0.001 ? projection_normal : vec3(0.0, 1.0, 0.0));
        vec3 ref_up = abs(n.y) > 0.95 ? vec3(0.0, 0.0, 1.0) : vec3(0.0, 1.0, 0.0);
        vec3 right = normalize(cross(ref_up, n));
        vec3 up = normalize(cross(n, right));
        mat_world = mat4(
            vec4(right, 0.0),
            vec4(up, 0.0),
            vec4(n, 0.0),
            MODEL_MATRIX[3]);
    } else {
        mat_world = mat4(
            normalize(INV_VIEW_MATRIX[0]),
            normalize(INV_VIEW_MATRIX[1]),
            normalize(INV_VIEW_MATRIX[2]),
            MODEL_MATRIX[3]);
    }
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
        vec2 inset_uv = mix(vec2(0.02), vec2(0.98), UV);
        UV = (inset_uv + vec2(col, row)) / vec2(h_frames, v_frames);
    }
}

float sample_channel(vec4 s, int ch) {
    if (ch == 1) return s.r;
    if (ch == 2) return s.g;
    if (ch == 3) return s.b;
    if (ch == 4) return max(s.r, max(s.g, s.b));
    return s.a;
}

void fragment() {
    vec4 alb = has_albedo_tex ? texture(albedo_tex, UV) : vec4(0.72, 0.82, 0.86, 1.0);
    float op = has_opacity_tex
        ? sample_channel(texture(opacity_tex, UV), opacity_channel)
        : (has_albedo_tex ? sample_channel(alb, opacity_channel) : 1.0);
    float edge_band = (particles_anim_h_frames * particles_anim_v_frames > 1) ? 0.08 : 0.04;
    float edge_mask = smoothstep(0.0, edge_band, tile_local_uv.x)
        * smoothstep(0.0, edge_band, 1.0 - tile_local_uv.x)
        * smoothstep(0.0, edge_band, tile_local_uv.y)
        * smoothstep(0.0, edge_band, 1.0 - tile_local_uv.y);
    vec3 base_color = alb.rgb * material_tint.rgb * COLOR.rgb;
    ALBEDO = base_color;
    if (has_normal_tex) {
        ROUGHNESS = 0.36;
        SPECULAR = 0.55;
        NORMAL_MAP = texture(normal_tex, UV).rgb;
        NORMAL_MAP_DEPTH = 0.75;
        EMISSION = base_color * 0.04;
    } else {
        ROUGHNESS = 0.88;
        SPECULAR = 0.08;
        EMISSION = base_color * 0.06;
    }
    ALPHA = clamp(op * edge_mask * material_tint.a * COLOR.a * 0.84, 0.0, 0.92);
}
