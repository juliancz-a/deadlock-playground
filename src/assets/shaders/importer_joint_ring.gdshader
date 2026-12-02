shader_type spatial;
render_mode unshaded, cull_disabled, depth_test_disabled;

uniform vec4 ring_color : source_color = vec4(1.0, 1.0, 1.0, 1.0);
uniform float is_selected = 0.0;
uniform vec4 select_ring_color : source_color = vec4(1.0, 0.94, 0.55, 1.0);

void vertex() {
    // Camera-facing billboard preserving instance scale
    float sx = length(MODEL_MATRIX[0].xyz);
    float sy = length(MODEL_MATRIX[1].xyz);
    float sz = length(MODEL_MATRIX[2].xyz);
    MODELVIEW_MATRIX = VIEW_MATRIX * mat4(
        INV_VIEW_MATRIX[0] * sx,
        INV_VIEW_MATRIX[1] * sy,
        INV_VIEW_MATRIX[2] * sz,
        MODEL_MATRIX[3]
    );
}

void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    float d = length(p);
    float aa = max(fwidth(d), 0.03);

    vec4 base_col = ring_color * COLOR;

    // Bold dark contrast outline (both inner & outer border) so rings pop clearly on pure white textures
    float outer_shadow = smoothstep(0.24 - aa, 0.24 + aa, d) * (1.0 - smoothstep(0.84 - aa, 0.84 + aa, d));
    // Crisp hollow main ring (transparent center so underlying mesh vertex stays visible)
    float main_ring = smoothstep(0.40 - aa, 0.40 + aa, d) * (1.0 - smoothstep(0.66 - aa, 0.66 + aa, d));
    // Outer selection highlight ring + dark backing when hovered or selected
    float sel_shadow = is_selected > 0.5
        ? smoothstep(0.72 - aa, 0.72 + aa, d) * (1.0 - smoothstep(1.00 - aa, 1.00 + aa, d))
        : 0.0;
    float sel_ring = is_selected > 0.5
        ? smoothstep(0.78 - aa, 0.78 + aa, d) * (1.0 - smoothstep(0.94 - aa, 0.94 + aa, d))
        : 0.0;

    vec3 dark_outline = vec3(0.02, 0.025, 0.035);
    vec3 col = dark_outline;
    float alpha = max(outer_shadow, sel_shadow) * 0.94 * base_col.a;

    if (main_ring > 0.001) {
        col = mix(col, base_col.rgb, main_ring);
        alpha = max(alpha, main_ring * base_col.a);
    }
    if (sel_ring > 0.001) {
        col = mix(col, select_ring_color.rgb, sel_ring);
        alpha = max(alpha, sel_ring * select_ring_color.a);
    }

    if (alpha < 0.02) {
        discard;
    }
    ALBEDO = col;
    ALPHA = alpha;
}

