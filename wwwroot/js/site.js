// ClinicBooking progressive UI helpers (zero external frameworks)

(function () {
    function resetSubmitButtons() {
        document.querySelectorAll('button[data-cb-submitting="true"]').forEach(function (btn) {
            btn.removeAttribute("data-cb-submitting");
            btn.classList.remove("is-loading");
            btn.removeAttribute("aria-busy");
            btn.disabled = false;
        });
    }

    document.addEventListener("submit", function (event) {
        var form = event.target;
        if (!form || form.tagName !== "FORM") return;
        var method = (form.getAttribute("method") || "get").toLowerCase();
        if (method !== "post") return;
        if (event.defaultPrevented) return;

        if (window.jQuery && typeof window.jQuery(form).valid === "function") {
            var validator = window.jQuery.data(form, "validator");
            if (validator && !window.jQuery(form).valid()) {
                return;
            }
        }

        var submitter = event.submitter || form.querySelector('button[type="submit"]:not(:disabled)');
        if (!submitter || submitter.disabled) return;

        submitter.setAttribute("data-cb-submitting", "true");
        submitter.classList.add("is-loading");
        submitter.setAttribute("aria-busy", "true");
        window.setTimeout(function () {
            submitter.disabled = true;
        }, 0);
    });

    window.addEventListener("pageshow", resetSubmitButtons);

    document.addEventListener("change", function (event) {
        var input = event.target;
        if (!input || !input.matches('input[data-pref-channel]')) return;

        var row = input.closest('[data-essential-row="true"]');
        if (!row) return;

        var toggles = Array.prototype.slice.call(row.querySelectorAll('input[data-pref-channel]'));
        var anyChecked = toggles.some(function (t) { return t.checked; });
        if (!anyChecked) {
            input.checked = true;
            var title = row.getAttribute("data-event-title") || "This notification";
            var liveRegion = document.querySelector('[data-cb-pref-live="true"]');
            if (liveRegion) {
                liveRegion.textContent = title + " is essential. Keep at least one channel enabled.";
            }
        }
    });
})();
