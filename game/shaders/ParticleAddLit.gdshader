shader_type spatial;
render_mode blend_add, depth_draw_never, cull_disabled, diffuse_lambert_wrap, ambient_light_disabled, fog_disabled;

global uniform vec4 deepsea_add_fog;
uniform sampler2D albedo_tex : source_color, filter_linear_mipmap, repeat_disable;
uniform sampler2D opacity_tex : filter_linear_mipmap, repeat_disable;
uniform sampler2D depth_tex : hint_depth_texture, filter_linear;
uniform bool has_albedo_tex = true;
uniform bool has_opacity_tex = false;
uniform int opacity_channel = 0;
uniform vec4 material_tint : source_color = vec4(1.0);
uniform int particles_anim_h_frames = 1;
uniform int particles_anim_v_frames = 1;
uniform bool particles_anim_loop = false;
uniform bool use_projection_normal = false;
uniform vec3 projection_normal = vec3(0.0, 1.0, 0.0);
uniform bool radial_soft_mask = false;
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
    MODELVIEW_NORMAL_MATRIX = mat3(MODELVIEW_MATRIX);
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
    vec4 alb = has_albedo_tex ? texture(albedo_tex, UV) : vec4(1.0);
    float op = has_opacity_tex
        ? sample_channel(texture(opacity_tex, UV), opacity_channel)
        : (has_albedo_tex ? sample_channel(alb, opacity_channel) : 1.0);
    float edge_mask = 1.0;
    if (particles_anim_h_frames * particles_anim_v_frames > 1) {
        edge_mask = smoothstep(0.0, 0.08, tile_local_uv.x)
            * smoothstep(0.0, 0.08, 1.0 - tile_local_uv.x)
            * smoothstep(0.0, 0.08, tile_local_uv.y)
            * smoothstep(0.0, 0.08, 1.0 - tile_local_uv.y);
    }
    float rad_dist = length(tile_local_uv - vec2(0.5)) * 2.0;
    float radial_falloff = smoothstep(1.0, radial_soft_mask ? 0.12 : 0.22, rad_dist);
    edge_mask *= radial_falloff * radial_falloff;

    float depth_fade = 1.0;
    float scene_depth_raw = texture(depth_tex, SCREEN_UV).r;
    if (scene_depth_raw > 0.00001) {
        vec4 scene_ndc = vec4(SCREEN_UV * 2.0 - 1.0, scene_depth_raw, 1.0);
        vec4 scene_view = INV_PROJECTION_MATRIX * scene_ndc;
        float scene_z = -scene_view.z / scene_view.w;
        float frag_z = -VERTEX.z;
        depth_fade = clamp((scene_z - frag_z) / 0.55, 0.0, 1.0);
    }

    float eff_op = (has_albedo_tex && has_opacity_tex) ? sqrt(max(op, 0.0)) : op;
    vec3 alb_clean = has_albedo_tex ? max(alb.rgb - vec3(0.005), vec3(0.0)) : vec3(1.0);
    if (!has_opacity_tex && opacity_channel == 0 && has_albedo_tex) {
        eff_op *= smoothstep(0.0, 0.14, max(alb_clean.r, max(alb_clean.g, alb_clean.b)));
    }
    float fog_dist = length(VERTEX);
    float fog_t = clamp((fog_dist - deepsea_add_fog.x) / max(deepsea_add_fog.y - deepsea_add_fog.x, 0.001), 0.0, 1.0);
    float fog_atten = clamp(1.0 - pow(fog_t, max(deepsea_add_fog.w, 0.05)) * clamp(deepsea_add_fog.z, 0.0, 1.0), 0.0, 1.0);
    ALBEDO = alb_clean * material_tint.rgb * max(COLOR.rgb, vec3(0.0)) * fog_atten;
    ROUGHNESS = 0.92;
    SPECULAR = 0.02;
    ALPHA = clamp(eff_op * edge_mask * depth_fade * material_tint.a * COLOR.a * 0.18, 0.0, 0.32);
}

void light() {
    // UE2 lit additive mist/bubble emitters (bUnlit=False, EnableVertexLighting=True)
    // remain dark against unlit night sky and only scatter light from nearby world lights.
    float ndotl = dot(NORMAL, LIGHT);
    float scatter = 0.24 + 0.76 * (0.5 + 0.5 * ndotl);
    float dir_scale = LIGHT_IS_DIRECTIONAL ? 0.03 : 0.26;
    DIFFUSE_LIGHT += (1.0 / PI) * scatter * dir_scale * ATTENUATION * LIGHT_COLOR;
}
