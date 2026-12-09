shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, diffuse_lambert_wrap, specular_schlick_ggx, ambient_light_disabled;

uniform sampler2D albedo_tex : source_color, filter_linear_mipmap, repeat_disable;
uniform sampler2D opacity_tex : filter_linear_mipmap, repeat_disable;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap, repeat_disable;
uniform sampler2D depth_tex : hint_depth_texture, filter_linear;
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
uniform float particle_roughness = 0.48;
uniform float particle_specular = 0.24;
uniform float normal_map_depth = 0.45;
uniform float soft_depth_dist = 0.55;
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
    vec4 alb = has_albedo_tex ? texture(albedo_tex, UV) : vec4(0.72, 0.82, 0.86, 1.0);
    float op = has_opacity_tex
        ? sample_channel(texture(opacity_tex, UV), opacity_channel)
        : (has_albedo_tex ? sample_channel(alb, opacity_channel) : 1.0);
    float edge_band = use_projection_normal
        ? 0.16
        : ((particles_anim_h_frames * particles_anim_v_frames > 1) ? 0.08 : 0.05);
    float edge_mask = smoothstep(0.0, edge_band, tile_local_uv.x)
        * smoothstep(0.0, edge_band, 1.0 - tile_local_uv.x)
        * smoothstep(0.0, edge_band, tile_local_uv.y)
        * smoothstep(0.0, edge_band, 1.0 - tile_local_uv.y);
    float rad_dist = length(tile_local_uv - vec2(0.5)) * 2.0;
    float radial_mask = smoothstep(1.0, use_projection_normal ? 0.56 : 0.78, rad_dist);
    edge_mask *= radial_mask;

    float depth_fade = 1.0;
    float scene_depth_raw = texture(depth_tex, SCREEN_UV).r;
    if (scene_depth_raw > 0.00001) {
        vec4 scene_ndc = vec4(SCREEN_UV * 2.0 - 1.0, scene_depth_raw, 1.0);
        vec4 scene_view = INV_PROJECTION_MATRIX * scene_ndc;
        float scene_z = -scene_view.z / scene_view.w;
        float frag_z = -VERTEX.z;
        float soft_dist = use_projection_normal ? 0.55 : (has_normal_tex ? soft_depth_dist : 0.42);
        depth_fade = clamp((scene_z - frag_z) / soft_dist, 0.0, 1.0);
    }

    float op_eff = op;
    if (has_normal_tex && particle_roughness < 0.30) {
        // Trim low-opacity DXT haze around spherical bubble contours so wet bubble
        // silhouettes stay crisp instead of washing out into milky clouds.
        op_eff = smoothstep(0.06, 0.78, op);
    }

    vec3 base_color = alb.rgb * material_tint.rgb * COLOR.rgb;
    if (has_normal_tex) {
        ALBEDO = base_color;
        ROUGHNESS = particle_roughness;
        SPECULAR = particle_specular;
        vec3 n = texture(normal_tex, UV).rgb;
        NORMAL_MAP = vec3(n.r, 1.0 - n.g, n.b);
        NORMAL_MAP_DEPTH = normal_map_depth;
        EMISSION = base_color * 0.012;
    } else if (!has_albedo_tex) {
        // Pure opacity-masked coastal/atmospheric mist (e.g. LowMist_Shader): softly catches
        // nocturnal moonlight and warm lanterns without brightening textured crash smoke.
        ALBEDO = base_color * 0.94;
        ROUGHNESS = 0.92;
        SPECULAR = 0.04;
        EMISSION = base_color * 0.105;
    } else {
        ALBEDO = base_color * 0.62;
        ROUGHNESS = 0.90;
        SPECULAR = 0.04;
        EMISSION = base_color * 0.004;
    }
    float alpha_scale = has_normal_tex ? (particle_roughness < 0.30 ? 0.80 : 0.72) : (!has_albedo_tex ? 0.88 : 0.76);
    ALPHA = clamp(op_eff * edge_mask * depth_fade * material_tint.a * COLOR.a * alpha_scale, 0.0, 0.88);
}

void light() {
    if (has_normal_tex) {
        // Normal-mapped underwater bubble sheets use front-facing diffuse shading without
        // omnidirectional scatter so unshadowed interior lamps behind bulkheads never flood them white.
        float ndotl = max(dot(NORMAL, LIGHT), 0.0);
        float dir_scale = LIGHT_IS_DIRECTIONAL ? 0.22 : 0.72;
        DIFFUSE_LIGHT += (1.0 / PI) * ndotl * dir_scale * ATTENUATION * LIGHT_COLOR;

        // Clamped GGX wet specular highlight driven by authored Glossiness / SpecularBrightness.
        if (ndotl > 0.0 && particle_specular > 0.30) {
            vec3 h_vec = normalize(LIGHT + VIEW);
            float ndoth = max(dot(NORMAL, h_vec), 0.0);
            float ndotv = max(dot(NORMAL, VIEW), 0.001);
            float a = max(0.08, particle_roughness * particle_roughness);
            float a2 = a * a;
            float denom = ndoth * ndoth * (a2 - 1.0) + 1.0;
            float dist_ggx = a2 / max(PI * denom * denom, 0.0001);
            float k = (particle_roughness + 1.0);
            k = (k * k) * 0.125;
            float geom = (ndotv / (ndotv * (1.0 - k) + k)) * (ndotl / (ndotl * (1.0 - k) + k));
            float fresnel = 0.04 + 0.96 * pow(1.0 - max(dot(h_vec, VIEW), 0.0), 5.0);
            float spec_brdf = (dist_ggx * geom * fresnel) / max(4.0 * ndotv * ndotl, 0.001);
            vec3 spec_contrib = min(vec3(2.2), spec_brdf * ndotl * particle_specular * dir_scale * ATTENUATION * LIGHT_COLOR);
            SPECULAR_LIGHT += spec_contrib;
        }
    } else {
        // Volumetric smoke scatters nearby point/fire lights warmly while attenuating nocturnal
        // directional moonlight so crash smoke stays sooty charcoal above the flames;
        // pure opacity-masked atmospheric mist (!has_albedo_tex) softly catches moonlight.
        float ndotl = dot(NORMAL, LIGHT);
        float scatter = 0.22 + 0.78 * (0.5 + 0.5 * ndotl);
        float dir_scale = LIGHT_IS_DIRECTIONAL ? (!has_albedo_tex ? 0.55 : 0.04) : 1.0;
        DIFFUSE_LIGHT += (1.0 / PI) * scatter * dir_scale * ATTENUATION * LIGHT_COLOR;
    }
}
