(() => {
    function getDirectSummary(dropdown) {
        for (const child of dropdown.children) {
            if (child.tagName === 'SUMMARY') {
                return child;
            }
        }

        return null;
    }

    function initializeHeaderDropdowns() {
        const dropdowns = Array.from(document.querySelectorAll('details[data-header-dropdown]'));
        if (dropdowns.length === 0) {
            return;
        }

        let pointerDown = false;
        let pointerResetTimer = null;

        const clearPointerDown = () => {
            pointerDown = false;
            if (pointerResetTimer !== null) {
                clearTimeout(pointerResetTimer);
                pointerResetTimer = null;
            }
        };

        const scheduleClearPointerDown = () => {
            if (!pointerDown) {
                return;
            }

            if (pointerResetTimer !== null) {
                clearTimeout(pointerResetTimer);
            }

            // Defer clearing until after the click event dispatches in the same gesture.
            pointerResetTimer = setTimeout(() => {
                pointerDown = false;
                pointerResetTimer = null;
            }, 0);
        };

        document.addEventListener('pointerdown', () => {
            pointerDown = true;
            if (pointerResetTimer !== null) {
                clearTimeout(pointerResetTimer);
                pointerResetTimer = null;
            }
        }, true);

        window.addEventListener('pointerup', scheduleClearPointerDown, true);
        window.addEventListener('pointercancel', clearPointerDown, true);
        window.addEventListener('blur', clearPointerDown);

        for (const dropdown of dropdowns) {
            // Opening one header menu closes any other open header menu.
            dropdown.addEventListener('toggle', () => {
                if (!dropdown.open) {
                    return;
                }

                for (const other of dropdowns) {
                    if (other !== dropdown && other.open) {
                        other.open = false;
                    }
                }
            });

            // Close when keyboard focus moves to a control outside this menu so the
            // floating .dropdown-panel cannot obscure subsequent controls in tab order.
            // Ignore null relatedTarget (e.g. clicking non-focusable text inside the panel)
            // and ignore focus changes during an in-progress pointer press so collapsing
            // an in-flow panel on narrow viewports does not shift the click target before
            // the click/toggle event completes.
            dropdown.addEventListener('focusout', event => {
                if (!dropdown.open || pointerDown) {
                    return;
                }

                const nextTarget = event.relatedTarget;
                if (nextTarget instanceof Node && !dropdown.contains(nextTarget)) {
                    dropdown.open = false;
                }
            });
        }

        document.addEventListener('click', event => {
            clearPointerDown();

            const target = event.target;
            if (!(target instanceof Node)) {
                return;
            }

            for (const dropdown of dropdowns) {
                if (dropdown.open && !dropdown.contains(target)) {
                    dropdown.open = false;
                }
            }
        });

        document.addEventListener('keydown', event => {
            clearPointerDown();

            if (event.key !== 'Escape') {
                return;
            }

            const activeElement = document.activeElement;
            let summaryToFocus = null;

            for (const dropdown of dropdowns) {
                if (!dropdown.open) {
                    continue;
                }

                // Closing hides the menu, so focus inside it returns to its <summary>.
                // When focus is already outside the menu, leave document.activeElement intact.
                const focusWasInside = activeElement !== null && dropdown.contains(activeElement);
                dropdown.open = false;

                if (focusWasInside && !summaryToFocus) {
                    summaryToFocus = getDirectSummary(dropdown);
                }
            }

            if (summaryToFocus) {
                summaryToFocus.focus();
            }
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', initializeHeaderDropdowns, { once: true });
    } else {
        initializeHeaderDropdowns();
    }
})();
