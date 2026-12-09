shader_type spatial;
render_mode blend_add, depth_draw_never, cull_disabled, unshaded, fog_disabled;

global uniform vec4 deepsea_add_fog;
uniform sampler2D albedo_tex : source_color, filter_linear_mipmap, repeat_disable;
uniform sampler2D opacity_tex : filter_linear_mipmap, repeat_disable;
uniform bool has_albedo_tex = true;
uniform bool has_opacity_tex = false;
uniform int opacity_channel = 0;
uniform vec4 material_tint : source_color = vec4(1.0);
uniform int particles_anim_h_frames = 1;
uniform int particles_anim_v_frames = 1;
uniform bool particles_anim_loop = false;
uniform bool use_projection_normal = false;
uniform vec3 projection_normal = vec3(0.0, 1.0, 0.0);
uniform float albedo_gamma_lift = 1.0;
uniform float emissive_gain = 1.0;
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
        edge_mask = smoothstep(0.0, 0.06, tile_local_uv.x)
            * smoothstep(0.0, 0.06, 1.0 - tile_local_uv.x)
            * smoothstep(0.0, 0.06, tile_local_uv.y)
            * smoothstep(0.0, 0.06, 1.0 - tile_local_uv.y);
    }
    float rad_dist = length(tile_local_uv - vec2(0.5)) * 2.0;
    float inner_rad = emissive_gain > 1.3 ? 0.36 : (radial_soft_mask ? 0.44 : 0.68);
    edge_mask *= smoothstep(1.0, inner_rad, rad_dist);
    float eff_op = (has_albedo_tex && has_opacity_tex) ? sqrt(max(op, 0.0)) : op;
    // Pure depth-fog transmittance (zero fog in-scattering): black DXT1 quad borders stay 0.0
    // (eliminating circular fog discs) while distant flames attenuate beneath dense underwater fog.
    float fog_dist = length(VERTEX);
    float fog_t = clamp((fog_dist - deepsea_add_fog.x) / max(deepsea_add_fog.y - deepsea_add_fog.x, 0.001), 0.0, 1.0);
    float fog_atten = clamp(1.0 - pow(fog_t, max(deepsea_add_fog.w, 0.05)) * clamp(deepsea_add_fog.z, 0.0, 1.0), 0.0, 1.0);
    // UE2 DX9 unlit additive sprites blend in gamma space; recover Forward+ sRGB-to-linear
    // warmth with saturation-preserving lift so dense fire tongues build vivid orange-gold cores
    // without clipping flat white, while high-EmissiveBrightness sparks trigger crisp Screen bloom.
    vec3 alb_clean = has_albedo_tex ? max(alb.rgb - vec3(0.005), vec3(0.0)) : vec3(1.0);
    vec3 base_col = alb_clean * material_tint.rgb * max(COLOR.rgb, vec3(0.0));
    float peak = max(base_col.r, max(base_col.g, base_col.b));
    if (albedo_gamma_lift < 0.99 && peak > 0.001) {
        vec3 chroma = pow(clamp(base_col / peak, vec3(0.0), vec3(1.0)), vec3(1.52));
        float mag_lift = min(pow(peak, albedo_gamma_lift - 1.0), 1.48);
        ALBEDO = chroma * (peak * mag_lift * 0.88 * emissive_gain) * fog_atten;
    } else {
        ALBEDO = base_col * emissive_gain * fog_atten;
    }
    ALPHA = clamp(eff_op * edge_mask * material_tint.a * COLOR.a, 0.0, 1.0);
}
