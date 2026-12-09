// Lands the watermark on the sample page once, when the page scrolls into view.
(() => {
  const sheet = document.querySelector(".sheet");
  if (!sheet) {
    return;
  }

  if (!("IntersectionObserver" in window)) {
    sheet.classList.add("is-stamped");
    return;
  }

  const observer = new IntersectionObserver((entries) => {
    if (entries.some((entry) => entry.isIntersecting)) {
      sheet.classList.add("is-stamped");
      observer.disconnect();
    }
  }, { threshold: 0.6 });

  observer.observe(sheet);
})();
