shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, diffuse_lambert_wrap, specular_disabled, ambient_light_disabled;

uniform sampler2D albedo_tex : source_color, filter_linear_mipmap, repeat_disable;
uniform sampler2D opacity_tex : filter_linear_mipmap, repeat_disable;
uniform sampler2D depth_tex : hint_depth_texture, filter_linear;
uniform bool has_albedo_tex = false;
uniform bool has_opacity_tex = false;
uniform int opacity_channel = 1;
uniform vec4 material_tint : source_color = vec4(1.0);
uniform vec3 ambient_tint : source_color = vec3(0.14, 0.28, 0.30);
uniform float ambient_floor = 0.52;
uniform float opacity_gain = 0.90;
uniform float soft_depth_dist = 0.45;
uniform int num_cols = 1;
uniform int num_rows = 1;

varying vec2 local_uv;

void vertex() {
    local_uv = UV;
    mat4 mat_world = mat4(
        normalize(INV_VIEW_MATRIX[0]),
        normalize(INV_VIEW_MATRIX[1]),
        normalize(INV_VIEW_MATRIX[2]),
        MODEL_MATRIX[3]);
    float ang = INSTANCE_CUSTOM.x;
    mat_world = mat_world * mat4(
        vec4(cos(ang), -sin(ang), 0.0, 0.0),
        vec4(sin(ang),  cos(ang), 0.0, 0.0),
        vec4(0.0, 0.0, 1.0, 0.0),
        vec4(0.0, 0.0, 0.0, 1.0));
    MODELVIEW_MATRIX = VIEW_MATRIX * mat_world;
    MODELVIEW_NORMAL_MATRIX = mat3(MODELVIEW_MATRIX);
    MODELVIEW_MATRIX = MODELVIEW_MATRIX * mat4(
        vec4(length(MODEL_MATRIX[0].xyz), 0.0, 0.0, 0.0),
        vec4(0.0, length(MODEL_MATRIX[1].xyz), 0.0, 0.0),
        vec4(0.0, 0.0, length(MODEL_MATRIX[2].xyz), 0.0),
        vec4(0.0, 0.0, 0.0, 1.0));

    float cols = max(1.0, float(num_cols));
    float rows = max(1.0, float(num_rows));
    float total = cols * rows;
    if (total > 1.5) {
        float tile = floor(clamp(INSTANCE_CUSTOM.y, 0.0, 0.9999) * total);
        float col = mod(tile, cols);
        float row = floor(tile / cols);
        vec2 inset_uv = mix(vec2(0.02), vec2(0.98), UV);
        UV = (inset_uv + vec2(col, row)) / vec2(cols, rows);
    }
}

float sample_channel(vec4 s, int ch) {
    if (ch < 0) return dot(s.rgb, vec3(0.299, 0.587, 0.114));
    if (ch == 1) return s.r;
    if (ch == 2) return s.g;
    if (ch == 3) return s.b;
    if (ch == 4) return max(s.r, max(s.g, s.b));
    return s.a;
}

void fragment() {
    vec4 alb = has_albedo_tex ? texture(albedo_tex, UV) : vec4(0.76, 0.88, 0.90, 1.0);
    float op_raw = has_opacity_tex
        ? sample_channel(texture(opacity_tex, UV), opacity_channel)
        : (has_albedo_tex ? sample_channel(alb, opacity_channel) : 1.0);
    // Reject DXT1 near-black compression floor while preserving sparse suspended marine-snow specks.
    float op = has_opacity_tex ? smoothstep(0.04, 0.32, op_raw) : op_raw;

    float edge = smoothstep(0.0, 0.06, local_uv.x)
        * smoothstep(0.0, 0.06, 1.0 - local_uv.x)
        * smoothstep(0.0, 0.06, local_uv.y)
        * smoothstep(0.0, 0.06, 1.0 - local_uv.y);

    float depth_fade = 1.0;
    float scene_depth_raw = texture(depth_tex, SCREEN_UV).r;
    if (scene_depth_raw > 0.00001) {
        vec4 scene_ndc = vec4(SCREEN_UV * 2.0 - 1.0, scene_depth_raw, 1.0);
        vec4 scene_view = INV_PROJECTION_MATRIX * scene_ndc;
        float scene_z = -scene_view.z / scene_view.w;
        float frag_z = -VERTEX.z;
        depth_fade = clamp((scene_z - frag_z) / max(0.05, soft_depth_dist), 0.0, 1.0);
    }

    vec3 base_col = alb.rgb * material_tint.rgb * COLOR.rgb;
    ALBEDO = base_col * 0.85;
    ROUGHNESS = 0.92;
    SPECULAR = 0.0;
    EMISSION = base_col * ambient_tint * ambient_floor;
    ALPHA = clamp(op * edge * depth_fade * material_tint.a * COLOR.a * opacity_gain, 0.0, 0.84);
}

void light() {
    float ndotl = dot(NORMAL, LIGHT);
    float scatter = 0.35 + 0.65 * (0.5 + 0.5 * ndotl);
    float dir_scale = LIGHT_IS_DIRECTIONAL ? 0.18 : 0.85;
    vec3 contrib = min(vec3(1.15), (1.0 / PI) * scatter * dir_scale * ATTENUATION * LIGHT_COLOR);
    DIFFUSE_LIGHT += contrib;
}
