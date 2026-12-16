const themeKey = "sms-gateway.theme";
const selector = document.querySelector("[data-theme-select]");

const dashboard = document.querySelector("[data-dashboard-refresh]");
if (dashboard) {
    const interval = Number(dashboard.dataset.dashboardRefresh) * 1000;
    const regionSelector = "[data-dashboard-region]";
    const regions = [...dashboard.querySelectorAll(regionSelector)];
    const notice = dashboard.querySelector("[data-dashboard-notice]");
    const message = dashboard.querySelector("[data-dashboard-message]");
    const login = dashboard.querySelector("[data-dashboard-login]");
    let timer;
    let pending = false;
    let expired = false;

    function scheduleRefresh() {
        window.clearTimeout(timer);
        if (!document.hidden && !expired) {
            timer = window.setTimeout(refreshDashboard, interval);
        }
    }

    async function refreshDashboard() {
        window.clearTimeout(timer);
        if (document.hidden || pending || expired) return;
        pending = true;
        const request = new AbortController();
        const timeout = window.setTimeout(() => request.abort(), interval);
        try {
            const response = await fetch(dashboard.dataset.dashboardUrl, {
                cache: "no-store",
                redirect: "manual",
                signal: request.signal
            });
            if (response.type === "opaqueredirect" || response.status === 401 || response.status === 403) {
                expired = true;
                notice.hidden = false;
                message.textContent = "Sesja wygasła. Zaloguj się, aby wznowić odświeżanie.";
                login.hidden = false;
                return;
            }
            if (!response.ok) throw new Error("Dashboard refresh failed");

            const fragment = document.createElement("template");
            fragment.innerHTML = await response.text();
            const snapshot = fragment.content.firstElementChild;
            const updatedRegions = snapshot?.matches("[data-dashboard-snapshot]")
                ? [...snapshot.querySelectorAll(regionSelector)] : [];
            if (updatedRegions.length !== regions.length ||
                regions.some((region, index) => region.dataset.dashboardRegion !== updatedRegions[index].dataset.dashboardRegion)) {
                throw new Error("Dashboard fragment does not match the page");
            }
            for (const [index, region] of regions.entries()) {
                const updated = updatedRegions[index];
                if (region.innerHTML !== updated.innerHTML) region.replaceChildren(...updated.childNodes);
            }
            notice.hidden = true;
        } catch {
            message.textContent = "Przegląd pokazuje dane z ostatniego udanego odświeżenia. Ponawiam połączenie.";
            notice.hidden = false;
        } finally {
            window.clearTimeout(timeout);
            pending = false;
            scheduleRefresh();
        }
    }

    document.addEventListener("visibilitychange", refreshDashboard);
    scheduleRefresh();
}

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
