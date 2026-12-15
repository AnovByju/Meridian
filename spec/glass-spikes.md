# Glass Spikes

## Results

| Spike | Pass/fail | Numbers |
|---|---|---|
| S1 Layering | PASS | XAML above WebView2=true; backdrop samples WebView2=true; acrylic/page pattern ratio=1.163; solid overlay mean delta=65.266; 1920×1080 capture |
| S2 Capture fallback | FAIL | engine capture avg=61.984 ms; p95=91.308 ms; max=102.487 ms; CPU=0.911%; frame p95 proxy=7.724 ms; 30 captures |
| S3 GPU shader | FAIL | frame avg=14.424 ms; p95=20.900 ms; visual match=87.335% to library math reference; 299 frames |
| S4 Cheap path | PASS | frame avg=14.539 ms; p95=21.100 ms; top-strip mean=197.652; 18px blur, 140% saturation |

## Recommendation

Use **Standard** as the default: WinUI `AcrylicBrush`/Composition blur, tint, saturation, and edge light. S1 proves XAML can sit above WebView2 and a composition backdrop can sample it; no capture fallback is needed.

Use **Liquid** only as an opt-in experimental tier. S3's p95 frame time exceeds the 16.7 ms budget and its 87.335% visual match is too low for a browser chrome default.

Use **Off** when battery saver is active, GPU capability is unknown, or measured frame p95 exceeds 16.7 ms. Auto-pick Standard on capable Windows GPUs; allow Liquid only for a single focused pill and after a frame-time gate.

## Parameter Map

- `displacementScale` -> WebGL displacement vector scale (`70` in the spike).
- `blurAmount` -> blur mix (`0.0625` maps to 18% sample mixing).
- `saturation` -> luma/color mix (`140` -> 140%).
- `aberrationIntensity` -> R/G/B channel scale offsets (`2` -> 1.10x / 1.00x / 0.80x).
- `elasticity` -> pointer-driven scale/translation (`0.15` target).
- `cornerRadius` -> SDF radius (`999px` maps to the 0.6 normalized shader radius).
- `overLight` -> light/dark tint and highlight behavior.

## Risks

- S1 is a real-run WinUI/WebView2 probe, but behavior may vary with Windows versions and high-contrast themes.
- S2 is a capture fallback, not a 30 fps compositor: p95 capture latency is 91.308 ms.
- S2 GPU cost is a frame-time proxy only; direct GPU utilization was not exposed.
- S3 is a single-pill WebGL port, not a full WinUI shader; visual match is to the library math reference, not a pixel-identical demo.
- S4 uses CSS `backdrop-filter` and is cheap enough for a narrow top strip, but its 21.100 ms p95 is above the 60 fps target.
