// Turns the page into shades of gray without rasterizing it: a CSS filter on the whole page would make Chromium
// print it as one image, so the computed colors are replaced by their luminance instead. Only raster content
// (images, canvases, videos) gets the grayscale filter. CSS background images (url(...)) keep their colors.
(() => {
  const context = document.createElement('canvas').getContext('2d');
  const luminance = (r, g, b) => Math.round(0.2126 * r + 0.7152 * g + 0.0722 * b);
  const gray = (r, g, b, a) => {
    const v = luminance(r, g, b);
    return a === undefined ? `rgb(${v}, ${v}, ${v})` : `rgba(${v}, ${v}, ${v}, ${a})`;
  };

  // The canvas normalizes any CSS color (named, hsl, oklch, ...) to #rrggbb or rgba(r, g, b, a). It ignores what is
  // not a color (currentcolor, auto, url(...)), which shows as the value set before staying in place; two different
  // values before tell a color from an ignored value.
  const normalize = (value) => {
    context.fillStyle = '#010203';
    context.fillStyle = value;
    const first = context.fillStyle;
    context.fillStyle = '#040506';
    context.fillStyle = value;
    return first === context.fillStyle ? first : null;
  };

  const grayColor = (value) => {
    if (!value || value === 'none' || value === 'transparent') {
      return null;
    }

    const normalized = normalize(value);
    if (normalized === null) {
      return null;
    }

    let match = /^#([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(normalized);
    if (match) {
      return gray(parseInt(match[1], 16), parseInt(match[2], 16), parseInt(match[3], 16));
    }

    match = /^rgba?\(([\d.]+),\s*([\d.]+),\s*([\d.]+)(?:,\s*([\d.]+))?\)$/.exec(normalized);
    return match ? gray(+match[1], +match[2], +match[3], match[4]) : null;
  };

  const rgbInText = /rgba?\(\s*([\d.]+)[\s,]+([\d.]+)[\s,]+([\d.]+)(?:\s*[,/]\s*([\d.]+%?))?\s*\)/g;
  const grayText = (value) => value.replace(rgbInText, (_, r, g, b, a) => gray(+r, +g, +b, a));

  const singleColors = [
    'color', 'background-color', 'border-top-color', 'border-right-color', 'border-bottom-color', 'border-left-color',
    'outline-color', 'text-decoration-color', 'text-emphasis-color', 'column-rule-color', 'caret-color',
    '-webkit-text-fill-color', '-webkit-text-stroke-color', 'fill', 'stroke', 'stop-color', 'flood-color', 'lighting-color',
  ];
  const colorLists = ['background-image', 'box-shadow', 'text-shadow', 'border-image-source'];

  const declarations = (style) => {
    const result = [];
    // Only colors that change are set: Chromium reports properties that are not set, such as
    // -webkit-text-fill-color, with their initial value (black), and setting that would override the text color.
    for (const property of singleColors) {
      const original = style.getPropertyValue(property);
      const value = grayColor(original);
      if (value && normalize(value) !== normalize(original)) {
        result.push([property, value]);
      }
    }

    for (const property of colorLists) {
      const value = style.getPropertyValue(property);
      if (value && value !== 'none' && rgbInText.test(value)) {
        rgbInText.lastIndex = 0;
        result.push([property, grayText(value)]);
      }

      rgbInText.lastIndex = 0;
    }

    return result;
  };

  const pseudoRules = [];
  let index = 0;
  for (const element of document.querySelectorAll('*')) {
    for (const [property, value] of declarations(getComputedStyle(element))) {
      element.style.setProperty(property, value, 'important');
    }

    for (const pseudo of ['::before', '::after', '::marker', '::first-letter', '::first-line']) {
      const style = getComputedStyle(element, pseudo);
      if ((pseudo === '::before' || pseudo === '::after') && style.getPropertyValue('content') === 'none') {
        continue;
      }

      const rules = declarations(style);
      if (rules.length > 0) {
        if (!element.hasAttribute('data-plasticpdf-gray')) {
          element.setAttribute('data-plasticpdf-gray', String(index++));
        }

        const selector = `[data-plasticpdf-gray="${element.getAttribute('data-plasticpdf-gray')}"]${pseudo}`;
        pseudoRules.push(`${selector}{${rules.map(([p, v]) => `${p}:${v} !important`).join(';')}}`);
      }
    }
  }

  for (const element of document.querySelectorAll('img, picture, canvas, video, image, object, embed')) {
    element.style.setProperty('filter', 'grayscale(1)', 'important');
  }

  if (pseudoRules.length > 0) {
    const style = document.createElement('style');
    style.textContent = pseudoRules.join('\n');
    (document.head || document.documentElement).appendChild(style);
  }
})();
