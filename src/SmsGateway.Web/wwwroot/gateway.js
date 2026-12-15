const themeKey = "sms-gateway.theme";
const selector = document.querySelector("[data-theme-select]");

const factorSetup = document.querySelector("[data-factor-setup]");
if (factorSetup) {
    const timer = factorSetup.querySelector("[data-factor-timer]");
    const confirm = factorSetup.querySelector("[data-factor-confirm]");
    const restart = document.querySelector("[data-factor-restart]");
    const responseStart = performance.getEntriesByType("navigation")[0]?.responseStart || performance.now();
    const startedAt = Date.now() - (performance.now() - responseStart);
    const duration = Number(factorSetup.dataset.remainingMs);
    const remaining = () => duration - Math.max(Date.now() - startedAt, performance.now() - responseStart);
    let timeout;

    function updateCountdown() {
        window.clearTimeout(timeout);
        const milliseconds = remaining();
        if (milliseconds <= 0) {
            document.removeEventListener("visibilitychange", updateCountdown);
            const key = factorSetup.querySelector("[data-secret]");
            key.value = "";
            key.defaultValue = "";
            confirm.reset();
            factorSetup.remove();
            restart.hidden = false;
            restart.querySelector("[data-factor-expired]").hidden = false;
            restart.querySelector('input[type="password"]').focus();
            return;
        }

        const seconds = Math.ceil(milliseconds / 1000);
        timer.textContent = `Pozostały czas ${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`;
        timeout = window.setTimeout(updateCountdown, milliseconds - (seconds - 1) * 1000);
    }

    confirm.addEventListener("submit", event => {
        if (remaining() <= 0) {
            event.preventDefault();
            updateCountdown();
        }
    });
    document.addEventListener("visibilitychange", updateCountdown);
    updateCountdown();
}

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
        if (event.persisted) location.replace(secret.dataset.returnUrl || "/admin/two-factor");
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
