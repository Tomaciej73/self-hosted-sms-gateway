const themeKey = "sms-gateway.theme";
const selector = document.querySelector("[data-theme-select]");

function applyTheme(value) {
    if (value === "light" || value === "dark") {
        document.documentElement.dataset.theme = value;
        return value;
    }

    document.documentElement.removeAttribute("data-theme");
    return "auto";
}

let theme = "auto";
try {
    theme = applyTheme(localStorage.getItem(themeKey));
} catch {
    // The system theme remains available when storage is disabled.
}

if (selector) {
    selector.value = theme;
    selector.addEventListener("change", () => {
        const value = applyTheme(selector.value);
        try {
            localStorage.setItem(themeKey, value);
        } catch {
            // The chosen theme still applies for this page.
        }
    });
}
