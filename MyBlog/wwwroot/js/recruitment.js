(() => {
    const inbox = document.querySelector('#recruitment-inbox');
    const all = inbox.querySelector('[data-review-all]');
    const forms = [...inbox.querySelectorAll('[data-review]')];

    async function review(form) {
        const card = form.closest('.recruitment-application');
        const status = card.querySelector('[data-status]');
        const report = card.querySelector('[data-report]');
        const responseBody = new URLSearchParams(new FormData(form));
        status.textContent = 'Running evidence review';
        report.replaceChildren();
        report.setAttribute('aria-busy', 'true');

        try {
            const response = await fetch(form.action, { method: 'POST', body: responseBody, headers: { 'X-Recruitment-Partial': '1' } });
            if (!response.ok) {
                status.textContent = response.status === 429
                    ? 'Review capacity is currently unavailable.'
                    : 'Review request failed.';
                return;
            }

            // This HTML comes from the same-origin Razor partial. Model text is HTML encoded there.
            report.innerHTML = await response.text();
            const outcome = report.querySelector('[data-outcome]');
            status.textContent = outcome?.dataset.outcome === 'passed'
                ? 'Report ready'
                : 'Report withheld';
        } catch {
            status.textContent = 'The server could not be reached.';
        } finally {
            report.removeAttribute('aria-busy');
        }
    }

    async function run(selected) {
        all.disabled = true;
        forms.forEach(form => { form.querySelector('button').disabled = true; });
        try {
            for (const form of selected) {
                await review(form);
            }
        } finally {
            all.disabled = false;
            forms.forEach(form => { form.querySelector('button').disabled = false; });
        }
    }

    forms.forEach(form => form.addEventListener('submit', event => {
        event.preventDefault();
        void run([form]);
    }));
    all.addEventListener('click', () => { void run(forms); });
    all.hidden = false;
})();
