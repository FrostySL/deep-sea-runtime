shader_type spatial;
render_mode cull_back, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D spec_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform bool has_normal = false;
uniform bool has_spec = false;
uniform vec2 uv_pan_speed = vec2(-0.02, 0.06);
uniform vec4 deep_color : source_color = vec4(0.002, 0.006, 0.011, 1.0);
uniform vec4 horizon_color : source_color = vec4(0.009, 0.020, 0.032, 1.0);
uniform float normal_strength : hint_range(0.0, 2.5) = 1.10;
uniform float uv_scale : hint_range(0.2, 10.0) = 1.65;

void fragment() {
    // Use three rotated, incommensurate wave octaves so large ocean BSP sheets never exhibit
    // periodic dot/grid repetition at grazing viewing angles.
    vec2 pan = length(uv_pan_speed) > 0.0005 ? uv_pan_speed : vec2(-0.02, 0.055);
    vec2 uv1 = UV * (uv_scale * 0.28) + TIME * pan * 0.72;
    vec2 u2 = vec2(UV.x * 0.766 - UV.y * 0.643, UV.x * 0.643 + UV.y * 0.766);
    vec2 uv2 = u2 * (uv_scale * 0.51) + TIME * vec2(-pan.y * 0.62, pan.x * 0.75) + vec2(0.37, 0.19);
    vec2 u3 = vec2(UV.x * -0.423 - UV.y * 0.906, UV.x * 0.906 - UV.y * 0.423);
    vec2 uv3 = u3 * (uv_scale * 0.97) + TIME * vec2(pan.x * 1.15, -pan.y * 0.95) + vec2(0.11, 0.63);

    vec3 n_blend = vec3(0.5, 0.5, 1.0);
    if (has_normal) {
        vec3 n1 = texture(normal_tex, uv1).rgb;
        vec3 n2 = texture(normal_tex, uv2).rgb;
        vec3 n3 = texture(normal_tex, uv3).rgb;
        n1.g = 1.0 - n1.g;
        n2.g = 1.0 - n2.g;
        n3.g = 1.0 - n3.g;
        vec2 d1 = n1.xy * 2.0 - 1.0;
        vec2 d2 = n2.xy * 2.0 - 1.0;
        vec2 d3 = n3.xy * 2.0 - 1.0;
        vec3 combined = normalize(vec3(d1 * 0.50 + d2 * 0.34 + d3 * 0.20, 1.0));
        n_blend = combined * 0.5 + 0.5;
    } else {
        float t = TIME * 1.15;
        float p1 = uv1.x * 11.0 + uv1.y * 6.0 + t * 1.3;
        float p2 = uv2.x * 16.0 - uv2.y * 12.0 - t * 1.7;
        float p3 = uv3.x * 27.0 + uv3.y * 21.0 + t * 2.3;
        float dx = cos(p1) * 0.095 + cos(p2) * 0.068 + cos(p3) * 0.040;
        float dz = sin(p1) * 0.085 - sin(p2) * 0.064 + sin(p3) * 0.036;
        n_blend = normalize(vec3(dx, dz, 1.0)) * 0.5 + 0.5;
    }

    float oil_spec = 0.78;
    if (has_spec) {
        float s1 = texture(spec_tex, uv1 * 0.75).r;
        float s2 = texture(spec_tex, uv2 * 0.85).r;
        oil_spec = clamp(mix(s1, s2, 0.48), 0.35, 1.0);
    }

    float ndotv = clamp(dot(normalize(NORMAL), normalize(VIEW)), 0.0, 1.0);
    float fresnel = pow(1.0 - ndotv, 4.2);

    ALBEDO = mix(deep_color.rgb, horizon_color.rgb, clamp(fresnel * 0.88 + 0.06, 0.0, 1.0));
    NORMAL_MAP = n_blend;
    NORMAL_MAP_DEPTH = normal_strength;
    ROUGHNESS = mix(0.115, 0.042, clamp(fresnel * 0.75 + oil_spec * 0.25, 0.0, 1.0));
    METALLIC = 0.08;
    SPECULAR = mix(0.86, 1.0, oil_spec);
}
