shader_type spatial;
render_mode unshaded, cull_disabled, depth_test_disabled;

void fragment() {
    // UV.y spans [0, 1] across the bone stick ribbon width.
    // Outer border is crisp near-black so bright cyan/yellow bones read cleanly over white textures.
    float edge = abs(UV.y - 0.5) * 2.0;
    float aa = max(fwidth(edge), 0.06);

    float outer_alpha = 1.0 - smoothstep(0.92 - aa, 1.0, edge);
    float core_mask = 1.0 - smoothstep(0.42 - aa, 0.42 + aa, edge);

    vec3 dark_outline = vec3(0.02, 0.025, 0.035);
    vec3 col = mix(dark_outline, COLOR.rgb, core_mask);
    float alpha = outer_alpha * COLOR.a * mix(0.92, 1.0, core_mask);

    if (alpha < 0.02) {
        discard;
    }
    ALBEDO = col;
    ALPHA = alpha;
}

