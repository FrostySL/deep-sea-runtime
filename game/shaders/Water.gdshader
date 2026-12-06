shader_type spatial;
render_mode cull_back, blend_mix, depth_draw_never, diffuse_burley, specular_schlick_ggx;

uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform bool has_normal = false;
uniform bool is_ocean_surface = false;
uniform vec4 water_color : source_color = vec4(0.006, 0.014, 0.018, 0.86);
uniform vec4 deep_color : source_color = vec4(0.002, 0.006, 0.009, 0.96);
uniform float roughness_value : hint_range(0.02, 0.6) = 0.065;
uniform float metallic_value : hint_range(0.0, 1.0) = 0.06;
uniform float specular_value : hint_range(0.0, 1.0) = 0.88;
uniform float normal_strength : hint_range(0.0, 2.0) = 0.85;
uniform float wave_speed : hint_range(0.0, 2.0) = 0.055;
uniform float uv_scale : hint_range(0.1, 8.0) = 1.8;

void fragment() {
    vec2 uv1 = UV * uv_scale + vec2(TIME * wave_speed, TIME * wave_speed * 0.62);
    vec2 uv2 = UV * (uv_scale * 1.47) + vec2(-TIME * wave_speed * 0.78, TIME * wave_speed * 0.43);
    vec2 uv3 = UV * (uv_scale * 2.83) + vec2(TIME * wave_speed * 1.18, -TIME * wave_speed * 0.91);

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
        vec3 combined = normalize(vec3(d1 * 0.55 + d2 * 0.38 + d3 * 0.25, 1.0));
        n_blend = combined * 0.5 + 0.5;
    } else {
        float t = TIME * (0.85 + wave_speed * 6.0);
        float p1 = uv1.x * 13.0 + uv1.y * 5.0 + t * 1.35;
        float p2 = uv2.x * 17.0 - uv2.y * 11.0 - t * 1.75;
        float p3 = uv3.x * 29.0 + uv3.y * 23.0 + t * 2.40;
        float p4 = uv3.x * -37.0 + uv3.y * 31.0 - t * 2.95;

        float dx = cos(p1) * 0.095 + cos(p2) * 0.070 + cos(p3) * 0.042 - cos(p4) * 0.028;
        float dz = sin(p1) * 0.085 - sin(p2) * 0.068 + sin(p3) * 0.038 + sin(p4) * 0.026;
        n_blend = normalize(vec3(dx, dz, 1.0)) * 0.5 + 0.5;
    }

    // Smoothly fade flat ocean/basin sheets right next to the camera so enclosed vehicles
    // rising out of water (e.g. Bathysphere shaft) never slice a flat water sheet through the cabin.
    float cam_dist = length(VERTEX);
    float near_fade = smoothstep(1.6, 3.8, cam_dist);

    float fresnel = pow(1.0 - clamp(dot(normalize(NORMAL), normalize(VIEW)), 0.0, 1.0), 5.0);
    vec3 shallow_cap = is_ocean_surface ? vec3(0.006, 0.014, 0.018) : vec3(0.018, 0.046, 0.054);
    vec3 base_tint = clamp(water_color.rgb * 0.24, deep_color.rgb, shallow_cap);
    vec3 col = mix(deep_color.rgb, base_tint, clamp(fresnel * 0.85 + 0.10, 0.0, 1.0));

    ALBEDO = col;
    NORMAL_MAP = n_blend;
    NORMAL_MAP_DEPTH = is_ocean_surface ? normal_strength * 1.15 : normal_strength;
    ROUGHNESS = is_ocean_surface ? min(roughness_value, 0.055) : roughness_value;
    METALLIC = metallic_value;
    SPECULAR = specular_value;
    ALPHA = clamp(mix(max(water_color.a, 0.78), 0.96, fresnel), 0.45, 0.96) * near_fade;
}
