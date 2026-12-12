(() => {
    const workspace = document.querySelector('#recruitment-inbox');
    const all = workspace.querySelector('[data-review-all]');
    const progress = workspace.querySelector('[data-progress]');
    const rows = [...workspace.querySelectorAll('[data-application]')];
    let running = false;

    function showState(row, state, message) {
        const indicator = row.querySelector('[data-state]');
        indicator.dataset.state = state;
        indicator.textContent = message;
    }

    function reset(row) {
        row.querySelector('[data-match]').textContent = 'Awaiting match';
        const scores = row.querySelector('[data-scores]');
        scores.replaceChildren();
        scores.hidden = true;
        const details = row.querySelector('[data-report-details]');
        details.open = false;
        details.hidden = true;
        details.querySelector('[data-report]').replaceChildren();
        showState(row, 'waiting', 'Queued');
    }

    async function review(row) {
        const form = row.querySelector('[data-review]');
        const details = row.querySelector('[data-report-details]');
        const panel = details.querySelector('[data-report]');
        showState(row, 'running', 'Reviewing with OpenAI');

        try {
            const response = await fetch(form.action, {
                method: 'POST',
                body: new URLSearchParams(new FormData(form)),
                headers: { 'X-Recruitment-Partial': '1' }
            });

            if (!response.ok) {
                showState(row, 'error', response.status === 429
                    ? 'Review capacity unavailable'
                    : 'Review request failed');
                return false;
            }

            // Same-origin Razor partial. Razor encodes the model text.
            panel.innerHTML = await response.text();
            const report = panel.querySelector('[data-outcome]');
            if (!report) {
                showState(row, 'error', 'Review response could not be read');
                return false;
            }

            details.hidden = false;
            if (report.dataset.outcome !== 'passed') {
                showState(row, 'withheld', report.querySelector('[data-validation]').textContent);
                return false;
            }

            const scores = row.querySelector('[data-scores]');
            for (const { dataset } of report.querySelectorAll('[data-score]')) {
                const score = document.createElement('li');
                score.textContent = dataset.score;
                scores.append(score);
            }
            scores.hidden = false;
            showState(row, 'passed', 'Validated');
            return true;
        } catch {
            showState(row, 'error', 'Review request could not be completed');
            return false;
        }
    }

    async function run(selected) {
        if (running) return;
        running = true;
        const buttons = [all, ...rows.map(row => row.querySelector('button'))];
        buttons.forEach(button => { button.disabled = true; });
        selected.forEach(reset);
        progress.textContent = 'Matching stored CV records to job codes…';

        try {
            const response = await fetch(workspace.dataset.matchesUrl);
            if (!response.ok) throw new Error('Match request failed');
            const matches = new Map((await response.json()).map(match => [match.applicationId, match]));
            const matched = selected.filter(row => {
                const match = matches.get(row.dataset.application);
                if (!match?.cvId || !match.jobId) {
                    showState(row, 'error', 'No matching CV and job');
                    return false;
                }
                row.querySelector('[data-match]').textContent = `${match.cvId} → ${match.jobId} · Rubric v${match.rubricVersion}`;
                showState(row, 'waiting', 'Matched');
                return true;
            });

            let validated = 0;
            for (let index = 0; index < matched.length; index++) {
                const row = matched[index];
                progress.textContent = `Matched ${matched.length} of ${selected.length}. Reviewing ${row.dataset.application} (${index + 1} of ${matched.length}).`;
                if (await review(row)) validated++;
            }
            const unsuccessful = selected.length - validated;
            progress.textContent = `Run complete. ${matched.length} matched. ${validated} validated.`
                + (unsuccessful ? ` ${unsuccessful} without a validated report.` : '');
        } catch {
            selected.forEach(row => showState(row, 'error', 'Match request failed'));
            progress.textContent = 'The server could not match the applications. Try again.';
        } finally {
            buttons.forEach(button => { button.disabled = false; });
            running = false;
        }
    }

    for (const row of rows) {
        row.querySelector('form').addEventListener('submit', event => {
            event.preventDefault();
            void run([row]);
        });
    }
    all.addEventListener('click', () => { void run(rows); });
    all.hidden = false;
})();
