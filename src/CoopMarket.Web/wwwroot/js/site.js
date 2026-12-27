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

        // Where the panels are part of the page, closing one as the pointer goes down would move what is being clicked
        // out from under it. The click closes the menu in that case.
        let focusFollowsPointer = false;
        document.addEventListener('pointerdown', () => { focusFollowsPointer = true; }, true);
        document.addEventListener('keydown', () => { focusFollowsPointer = false; }, true);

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
            // Ignore null relatedTarget (e.g. clicking non-focusable text inside the panel).
            dropdown.addEventListener('focusout', event => {
                if (!dropdown.open || focusFollowsPointer) {
                    return;
                }

                const nextTarget = event.relatedTarget;
                if (nextTarget instanceof Node && !dropdown.contains(nextTarget)) {
                    dropdown.open = false;
                }
            });
        }

        document.addEventListener('click', event => {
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
