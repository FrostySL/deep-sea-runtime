shader_type spatial;
render_mode cull_back, blend_mix, depth_draw_never, diffuse_burley, specular_schlick_ggx;

uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D spec_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D gloss_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D emissive_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D emissive_mask_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D opacity_tex : filter_linear_mipmap_anisotropic, repeat_enable;

uniform bool has_albedo = false;
uniform bool has_normal = false;
uniform bool has_spec_mask = false;
uniform bool has_gloss_mask = false;
uniform bool has_emissive = false;
uniform bool has_emissive_mask = false;
uniform bool has_opacity = false;

uniform int spec_mask_ch = 1;
uniform int gloss_mask_ch = 1;
uniform int emissive_mask_ch = 1;
uniform int opacity_ch = 0;

uniform vec4 diffuse_color : source_color = vec4(1.0);
uniform vec4 emissive_color : source_color = vec4(1.0);
uniform float emissive_energy = 0.0;
uniform float base_roughness = 0.16;
uniform float base_metallic = 0.12;
uniform float base_specular = 0.45;
uniform float opacity_scale = 0.85;
uniform float glass_fresnel = 0.0;
uniform vec3 glass_tint = vec3(0.76, 0.86, 0.88);

float pick_ch(vec4 c, int ch) {
    if (ch < 0) return dot(c.rgb, vec3(0.299, 0.587, 0.114));
    if (ch == 0) return c.a;
    if (ch == 1) return c.r;
    if (ch == 2) return c.g;
    return c.b;
}

void fragment() {
    vec4 alb = has_albedo ? texture(albedo_tex, UV) : vec4(1.0);
    float op = has_opacity ? pick_ch(texture(opacity_tex, UV), opacity_ch) : alb.a;

    ALBEDO = alb.rgb * diffuse_color.rgb;

    if (has_normal) {
        vec3 n = texture(normal_tex, UV).rgb;
        NORMAL_MAP = vec3(n.r, 1.0 - n.g, n.b);
        NORMAL_MAP_DEPTH = 0.85;
    }

    float spec_m = has_spec_mask ? pick_ch(texture(spec_mask_tex, UV), spec_mask_ch) : 1.0;
    float gloss_m = has_gloss_mask ? pick_ch(texture(gloss_mask_tex, UV), gloss_mask_ch) : 1.0;
    ROUGHNESS = clamp(mix(0.65, base_roughness, spec_m * gloss_m), 0.06, 0.90);
    METALLIC = clamp(base_metallic * spec_m, 0.0, 0.85);
    float fres = 0.0;
    if (glass_fresnel > 0.001) {
        float ndv = clamp(abs(dot(normalize(NORMAL), normalize(VIEW))), 0.0, 1.0);
        fres = 0.06 + 0.94 * pow(1.0 - ndv, 2.0);
        ALBEDO = mix(ALBEDO, glass_tint, clamp(fres * 0.45, 0.0, 0.45));
        // Physical forward-scattering through grimy/frosted glass when backlit by interior/dock lights.
        BACKLIGHT = mix(ALBEDO, glass_tint, 0.35) * clamp(0.45 + op * 0.75, 0.45, 1.0);
    }
    SPECULAR = clamp(base_specular * spec_m + fres * glass_fresnel * 0.65, 0.0, 0.95);

    if (has_emissive && emissive_energy > 0.001) {
        float em_m = has_emissive_mask ? pick_ch(texture(emissive_mask_tex, UV), emissive_mask_ch) : 1.0;
        EMISSION = texture(emissive_tex, UV).rgb * emissive_color.rgb * emissive_energy * em_m;
    }

    float base_alpha = op * opacity_scale;
    float fres_alpha = glass_fresnel > 0.001 ? fres * glass_fresnel * 0.55 : 0.0;
    ALPHA = clamp(max(base_alpha, fres_alpha) + base_alpha * fres * 0.30, 0.0, 0.96);
}
