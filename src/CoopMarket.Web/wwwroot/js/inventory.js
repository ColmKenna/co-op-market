(() => {
    const quantity = document.getElementById('Available');
    const threshold = document.getElementById('LowStockThreshold');
    const dialog = document.getElementById('reserved-stock');
    dialog.addEventListener('close', () => quantity.focus());
    if (dialog.open) {
        dialog.close();
        dialog.showModal();
    }
    quantity.addEventListener('invalid', event => {
        if (quantity.validity.rangeUnderflow && quantity.valueAsNumber >= 0) {
            event.preventDefault();
            dialog.showModal();
        }
    });
    threshold.addEventListener('invalid', () => {
        if (threshold.validity.rangeUnderflow) {
            document.getElementById('threshold-error').textContent = 'Low-stock threshold must be at least 1';
        }
    });
    threshold.addEventListener('input', () => document.getElementById('threshold-error').textContent = '');
})();
