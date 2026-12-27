// Pre-apply saved theme to avoid flash before Blazor and theme-manager load
(function () {
  var saved = null;
  try {
    saved = localStorage.getItem("theme-mode-global");
    if (!saved) {
      localStorage.setItem("theme-mode-global", "light");
    }
  } catch {}
  var isDark = saved === "dark"; // Default to Warm Technical Editorial light
  if (isDark) {
    document.body.classList.remove("theme-light");
    document.body.classList.add("theme-dark");
    document.documentElement.setAttribute("data-bs-theme", "dark");
  } else {
    document.body.classList.add("theme-light");
    document.body.classList.remove("theme-dark");
    document.documentElement.setAttribute("data-bs-theme", "light");
  }
})();
