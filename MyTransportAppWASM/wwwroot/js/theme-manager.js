(function () {
    function safeGetItem(key) {
        try {
            return localStorage.getItem(key);
        } catch {
            return null;
        }
    }

    function safeSetItem(key, value) {
        try {
            localStorage.setItem(key, value);
        } catch {
            // Ignore storage access errors in restricted environments
        }
    }

    function applyThemeClasses(isDarkMode) {
        var shouldBeLight = !isDarkMode;
        if (document.body.classList.contains('theme-light') !== shouldBeLight) {
            document.body.classList.toggle('theme-light', shouldBeLight);
        }
        if (document.body.classList.contains('theme-dark') !== !!isDarkMode) {
            document.body.classList.toggle('theme-dark', !!isDarkMode);
        }
        document.documentElement.setAttribute('data-bs-theme', isDarkMode ? 'dark' : 'light');
    }

    // Pre-apply saved theme immediately to avoid flash before Blazor mounts
    var saved = safeGetItem('theme-mode-global');
    if (!saved) {
        safeSetItem('theme-mode-global', 'light');
    }
    if (document.body) {
        applyThemeClasses(saved === 'dark');
    }

    window.themeManager = {
        setTheme: function (isDarkMode) {
            var nextTheme = isDarkMode ? 'dark' : 'light';
            applyThemeClasses(!!isDarkMode);
            if (safeGetItem('theme-mode-global') !== nextTheme) {
                safeSetItem('theme-mode-global', nextTheme);
            }
        }
    };
})();
