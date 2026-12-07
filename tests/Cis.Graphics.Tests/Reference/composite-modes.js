// Composites pairs of colors in every COLR composite mode a 2D canvas has (all but Clear and Destination), with the
// browser's own implementation of W3C Compositing and Blending Level 1, for CompositingTests to compare against.
//
// Run in Chrome on a blank page (for instance through the devtools protocol's Runtime.evaluate) and save the string
// it returns as composite-modes.txt. Canvases read back on the CPU (willReadFrequently) composite in software Skia,
// in 8 bits per channel: the tests allow for that rounding.
(() => {
  const modes = {
    1: "copy", 3: "source-over", 4: "destination-over", 5: "source-in", 6: "destination-in", 7: "source-out",
    8: "destination-out", 9: "source-atop", 10: "destination-atop", 11: "xor", 12: "lighter", 13: "screen",
    14: "overlay", 15: "darken", 16: "lighten", 17: "color-dodge", 18: "color-burn", 19: "hard-light",
    20: "soft-light", 21: "difference", 22: "exclusion", 23: "multiply", 24: "hue", 25: "saturation", 26: "color",
    27: "luminosity",
  };

  // Channels at the formulas' branch points (0, 0.25, 0.5, 1) and between them, from a fixed seed.
  let seed = 12345;
  const random = () => (seed = (seed * 1103515245 + 12345) % 2147483648) / 2147483648;
  const levels = [0, 32, 64, 96, 128, 160, 192, 224, 255];
  const channel = () => (random() < 0.5 ? levels[Math.floor(random() * levels.length)] : Math.floor(random() * 256));
  const alphas = [255, 255, 224, 191, 160, 128];
  const color = () => [channel(), channel(), channel(), alphas[Math.floor(random() * alphas.length)]];
  const pairs = [
    [[255, 0, 0, 255], [0, 0, 255, 255]],
    [[0, 0, 0, 255], [255, 255, 255, 255]],
    [[255, 255, 255, 255], [0, 0, 0, 255]],
    [[128, 128, 128, 255], [64, 192, 32, 255]],
  ];
  while (pairs.length < 48) pairs.push([color(), color()]);

  const canvas = document.createElement("canvas");
  canvas.width = canvas.height = 1;
  const context = canvas.getContext("2d", { willReadFrequently: true });
  const style = ([r, g, b, a]) => `rgba(${r}, ${g}, ${b}, ${a / 255})`;
  const lines = [];
  for (const [mode, operation] of Object.entries(modes)) {
    for (const [source, backdrop] of pairs) {
      context.globalCompositeOperation = "source-over";
      context.clearRect(0, 0, 1, 1);
      context.fillStyle = style(backdrop);
      context.fillRect(0, 0, 1, 1);
      context.globalCompositeOperation = operation;
      context.fillStyle = style(source);
      context.fillRect(0, 0, 1, 1);
      const result = context.getImageData(0, 0, 1, 1).data;
      lines.push([mode, ...source, ...backdrop, ...result].join(" "));
    }
  }
  return `# mode, source RGBA, backdrop RGBA, result RGBA (straight alpha, bytes), from ${navigator.userAgent}\n` + lines.join("\n") + "\n";
})();
