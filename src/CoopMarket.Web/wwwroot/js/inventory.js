(() => {
    const quantity = document.getElementById('Available');
    const threshold = document.getElementById('LowStockThreshold');
    const dialog = document.getElementById('reserved-stock');
    dialog.addEventListener('close', () => quantity.focus());
    if (dialog.open) {
        dialog.close();
        dialog.showModal();
    }
    function validate(field, error, message) {
        field.addEventListener('invalid', event => {
            event.preventDefault();
            field.setAttribute('aria-invalid', 'true');
            field.classList.add('input-validation-error');
            if (field === quantity && quantity.validity.rangeUnderflow && quantity.valueAsNumber >= 0) {
                if (!dialog.open) dialog.showModal();
                return;
            }

            error.classList.remove('field-validation-valid');
            error.classList.add('field-validation-error');
            error.textContent = message;
            if (!dialog.open && field.form.querySelector(':invalid') === field) field.focus();
        });
        field.addEventListener('input', () => {
            field.removeAttribute('aria-invalid');
            field.classList.remove('input-validation-error');
            error.textContent = '';
            error.classList.remove('field-validation-error');
            error.classList.add('field-validation-valid');
        });
    }

    validate(quantity, document.getElementById('available-error'),
        `Enter a whole number of at least ${quantity.min}.`);
    validate(threshold, document.getElementById('threshold-error'),
        'Low-stock threshold must be a whole number of at least 1.');
})();
