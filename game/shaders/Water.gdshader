shader_type spatial;
render_mode cull_back, blend_mix, depth_draw_never, diffuse_burley, specular_schlick_ggx;

uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform bool has_normal = false;
uniform vec4 water_color : source_color = vec4(0.02, 0.075, 0.085, 0.74);
uniform vec4 deep_color : source_color = vec4(0.006, 0.022, 0.028, 0.92);
uniform float roughness_value : hint_range(0.02, 0.6) = 0.12;
uniform float metallic_value : hint_range(0.0, 1.0) = 0.04;
uniform float normal_strength : hint_range(0.0, 2.0) = 0.65;
uniform float wave_speed : hint_range(0.0, 2.0) = 0.05;
uniform float uv_scale : hint_range(0.1, 8.0) = 1.6;

void fragment() {
    vec2 uv1 = UV * uv_scale + vec2(TIME * wave_speed, TIME * wave_speed * 0.65);
    vec2 uv2 = UV * (uv_scale * 1.37) + vec2(-TIME * wave_speed * 0.8, TIME * wave_speed * 0.45);

    vec3 n_blend = vec3(0.5, 0.5, 1.0);
    if (has_normal) {
        vec3 n1 = texture(normal_tex, uv1).rgb;
        vec3 n2 = texture(normal_tex, uv2).rgb;
        n1.g = 1.0 - n1.g;
        n2.g = 1.0 - n2.g;
        n_blend = normalize(vec3((n1.xy + n2.xy) - 1.0, 1.0)) * 0.5 + 0.5;
    } else {
        float w1 = sin(uv1.x * 14.0 + TIME * 1.4) * cos(uv1.y * 12.0 - TIME * 1.1);
        float w2 = sin(uv2.x * 19.0 - TIME * 1.8) * cos(uv2.y * 16.0 + TIME * 1.3);
        n_blend = normalize(vec3((w1 + w2) * 0.08, (w1 - w2) * 0.08, 1.0)) * 0.5 + 0.5;
    }

    // Smoothly fade flat ocean/basin sheets right next to the camera so enclosed vehicles
    // rising out of water (e.g. Bathysphere shaft) never slice a flat water sheet through the cabin.
    float cam_dist = length(VERTEX);
    float near_fade = smoothstep(1.6, 3.8, cam_dist);

    float fresnel = pow(1.0 - clamp(dot(normalize(NORMAL), normalize(VIEW)), 0.0, 1.0), 4.0);
    vec3 base_tint = clamp(water_color.rgb * 0.55, vec3(0.01, 0.035, 0.042), vec3(0.06, 0.14, 0.15));
    vec3 col = mix(deep_color.rgb, base_tint, clamp(fresnel * 0.95 + 0.20, 0.0, 1.0));

    ALBEDO = col;
    NORMAL_MAP = n_blend;
    NORMAL_MAP_DEPTH = normal_strength;
    ROUGHNESS = roughness_value;
    METALLIC = metallic_value;
    SPECULAR = 0.52;
    ALPHA = clamp(mix(water_color.a * 0.85, 0.92, fresnel), 0.25, 0.92) * near_fade;
}
