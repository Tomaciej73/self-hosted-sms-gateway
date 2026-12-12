const themeKey = "sms-gateway.theme";
const selector = document.querySelector("[data-theme-select]");

const secret = document.querySelector("[data-secret]");
const copy = document.querySelector("[data-copy-secret]");
if (secret && copy) {
    copy.hidden = false;
    copy.setAttribute("aria-live", "polite");
    copy.addEventListener("click", async () => {
        try {
            await navigator.clipboard.writeText(secret.value);
            copy.textContent = "Skopiowano";
        } catch {
            secret.select();
            copy.textContent = "Zaznaczono. Wybierz Kopiuj na urządzeniu.";
        }
    });
    window.addEventListener("pagehide", () => {
        secret.value = "";
        secret.defaultValue = "";
    });
    window.addEventListener("pageshow", event => {
        if (event.persisted) location.replace("/admin/two-factor");
    });
}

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
