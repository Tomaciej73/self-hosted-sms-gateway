const selector = document.querySelector("[data-theme-select]");
if (selector) {
    const applyTheme = (value) => {
        if (value === "system" || value === "auto") {
            document.documentElement.removeAttribute("data-theme");
        } else {
            document.documentElement.dataset.theme = value;
        }
    };
    try {
        selector.value = localStorage.getItem("sms-gateway.theme") || "auto";
        applyTheme(selector.value || "auto");
        selector.addEventListener("change", () => {
            applyTheme(selector.value);
            localStorage.setItem("sms-gateway.theme", selector.value);
        });
    } catch {
        selector.addEventListener("change", () => applyTheme(selector.value));
    }
}
