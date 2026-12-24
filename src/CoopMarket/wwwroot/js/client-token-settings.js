document.addEventListener('DOMContentLoaded', function () {
    const checkbox = document.getElementById('allow-offline-access');
    const panel = document.getElementById('refresh-token-settings');

    function togglePanel(announce) {
        if (!checkbox || !panel) {
            return;
        }
        const isVisible = checkbox.checked;
        if (typeof setConditionalSectionVisible === 'function') {
            setConditionalSectionVisible(panel, isVisible);
        } else {
            panel.style.display = isVisible ? 'block' : 'none';
            panel.querySelectorAll('input, select, textarea, button').forEach(control => {
                control.disabled = !isVisible;
            });
        }

        if (announce && typeof announceStatus === 'function') {
            announceStatus(isVisible
                ? 'Refresh token settings shown.'
                : 'Refresh token settings hidden.');
        }
    }

    if (checkbox && panel) {
        checkbox.addEventListener('change', function () {
            togglePanel(true);
        });
        togglePanel(false);
    }
});
