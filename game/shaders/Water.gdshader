shader_type spatial;
render_mode cull_back, blend_mix, depth_draw_never, diffuse_burley, specular_schlick_ggx;

uniform sampler2D depth_tex : hint_depth_texture, filter_nearest;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform bool has_normal = false;
uniform vec4 water_color : source_color = vec4(0.02, 0.075, 0.085, 0.74);
uniform vec4 deep_color : source_color = vec4(0.006, 0.022, 0.028, 0.92);
uniform float roughness_value : hint_range(0.02, 0.6) = 0.12;
uniform float metallic_value : hint_range(0.0, 1.0) = 0.04;
uniform float normal_strength : hint_range(0.0, 2.0) = 0.65;
uniform float wave_height : hint_range(0.0, 0.5) = 0.09;
uniform float wave_speed : hint_range(0.0, 2.0) = 0.05;
uniform float uv_scale : hint_range(0.01, 8.0) = 0.12;

varying vec3 world_pos;
varying vec3 world_normal;

void vertex() {
    world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    world_normal = normalize(MODEL_NORMAL_MATRIX * NORMAL);
}

// Slope of one travelling wave in the world XZ plane.
vec2 wave(vec2 p, vec2 dir, float length_m, float height) {
    float k = TAU / length_m;
    float phase = dot(p, dir) * k + TIME * sqrt(9.8 * k);
    return dir * cos(phase) * height * k;
}

void fragment() {
    // The map's water polygons are far too large to displace, so waves only bend the normal.
    vec2 p = world_pos.xz;
    vec2 slope = wave(p, vec2(0.80, 0.60), 7.0, wave_height)
        + wave(p, vec2(-0.45, 0.89), 4.1, wave_height * 0.55)
        + wave(p, vec2(0.97, -0.24), 2.3, wave_height * 0.28)
        + wave(p, vec2(-0.71, -0.70), 1.1, wave_height * 0.12);
    if (has_normal) {
        vec2 uv1 = p * uv_scale + vec2(TIME * wave_speed, TIME * wave_speed * 0.65);
        vec2 uv2 = p * (uv_scale * 1.37) + vec2(-TIME * wave_speed * 0.8, TIME * wave_speed * 0.45);
        slope += (texture(normal_tex, uv1).rg + texture(normal_tex, uv2).rg - 1.0) * normal_strength * 0.5;
    }
    // Ripples only apply to level water; vertical sheets keep their authored normal.
    vec3 n = world_normal;
    if (abs(n.y) > 0.7) {
        n = normalize(vec3(-slope.x, sign(n.y), -slope.y));
    }
    NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

    float fresnel = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 4.0);
    vec3 base_tint = clamp(water_color.rgb * 0.55, vec3(0.01, 0.035, 0.042), vec3(0.06, 0.14, 0.15));

    // Length of water seen through the surface: thin puddles stay clear, deep water hides its floor.
    float depth = texture(depth_tex, SCREEN_UV).r;
    vec4 behind = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, depth, 1.0);
    float thickness = max(VERTEX.z - behind.z / behind.w, 0.0);
    float murk = world_normal.y < 0.0 ? 0.0 : 1.0 - exp(-thickness * 1.6);

    ALBEDO = mix(deep_color.rgb, base_tint, clamp(fresnel * 0.95 + 0.20, 0.0, 1.0));
    ROUGHNESS = roughness_value;
    METALLIC = metallic_value;
    SPECULAR = 0.52;
    ALPHA = max(mix(water_color.a * 0.5, 0.998, murk), fresnel * 0.95);
}
