shader_type spatial;
render_mode unshaded, cull_disabled, blend_add, depth_draw_never;

uniform sampler2D albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D opacity_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform bool has_albedo = false;
uniform bool has_opacity = false;
uniform int opacity_ch = 0;
uniform vec4 diffuse_color : source_color = vec4(1.0);
uniform float energy = 0.55;
uniform bool particle_translucent_rgb = false;
uniform bool compress_hdr = true;
uniform vec2 uv_pan_speed = vec2(0.0);
uniform vec2 uv_pan_osc_amp = vec2(0.0);
uniform float uv_pan_osc_freq = 0.0;
uniform vec2 uv_scale_amp = vec2(0.0);
uniform float uv_rotate_speed = 0.0;
uniform vec4 color_cycle_a : source_color = vec4(1.0);
uniform vec4 color_cycle_b : source_color = vec4(1.0);
uniform float color_cycle_freq = 0.0;

float pick_ch(vec4 c, int ch) {
    if (ch == 0) return c.a;
    if (ch == 1) return c.r;
    if (ch == 2) return c.g;
    return c.b;
}

vec2 animate_uv(vec2 base_uv) {
    vec2 uv = base_uv;
    if (abs(uv_rotate_speed) > 0.0001 || dot(uv_scale_amp, uv_scale_amp) > 0.000001) {
        vec2 centered = uv - vec2(0.5);
        if (dot(uv_scale_amp, uv_scale_amp) > 0.000001) {
            vec2 scale = max(vec2(0.05), vec2(1.0) + uv_scale_amp * sin(TIME * 2.0));
            centered *= scale;
        }
        if (abs(uv_rotate_speed) > 0.0001) {
            float ang = TIME * uv_rotate_speed;
            float c = cos(ang);
            float sn = sin(ang);
            centered = vec2(centered.x * c - centered.y * sn, centered.x * sn + centered.y * c);
        }
        uv = centered + vec2(0.5);
    }
    vec2 pan_osc = uv_pan_osc_freq > 0.0001
        ? uv_pan_osc_amp * sin(TIME * uv_pan_osc_freq * 6.2831853)
        : vec2(0.0);
    return uv + uv_pan_speed * TIME + pan_osc;
}

vec3 compress_neon_hdr(vec3 raw_em) {
    float peak = max(raw_em.r, max(raw_em.g, raw_em.b));
    if (peak <= 1.0) return raw_em;
    vec3 chroma = raw_em / peak;
    float sat_exp = 1.0 + clamp((peak - 1.0) * 0.10, 0.0, 0.45);
    vec3 vivid_chroma = pow(clamp(chroma, vec3(0.0), vec3(1.0)), vec3(sat_exp));
    float compressed_peak = 1.0 + log(1.0 + (peak - 1.0) * 0.55) * 1.15;
    return vivid_chroma * compressed_peak;
}

void fragment() {
    vec2 anim_uv = animate_uv(UV);
    vec4 alb = has_albedo ? texture(albedo_tex, anim_uv) : vec4(1.0);
    vec3 cycle_tint = color_cycle_freq > 0.0001
        ? mix(color_cycle_a.rgb, color_cycle_b.rgb, 0.5 + 0.5 * sin(TIME * color_cycle_freq * 6.2831853))
        : vec3(1.0);
    if (particle_translucent_rgb) {
        ALBEDO = alb.rgb * diffuse_color.rgb * COLOR.rgb * cycle_tint;
        ALPHA = 1.0;
    } else {
        float op = has_opacity ? pick_ch(texture(opacity_tex, anim_uv), opacity_ch) : alb.a;
        vec3 raw_col = alb.rgb * diffuse_color.rgb * energy * op * cycle_tint;
        ALBEDO = compress_hdr ? compress_neon_hdr(raw_col) : raw_col;
        ALPHA = clamp(op * energy, 0.0, 1.0);
    }
}
