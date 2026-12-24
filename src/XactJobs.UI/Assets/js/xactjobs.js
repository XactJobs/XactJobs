// XactJobs Dashboard JavaScript

document.addEventListener('DOMContentLoaded', function () {
    // Send the antiforgery token with every htmx request (the API checks it on the requests that change data)
    const antiforgery = document.querySelector('meta[name="xactjobs-antiforgery"]');

    document.body.addEventListener('htmx:configRequest', function (evt) {
        if (antiforgery && antiforgery.dataset.header) {
            evt.detail.headers[antiforgery.dataset.header] = antiforgery.content;
        }
    });

    // Spinner on the button while its request runs
    document.body.addEventListener('htmx:beforeRequest', function (evt) {
        const btn = evt.detail.elt;
        if (btn.tagName === 'BUTTON') {
            btn.disabled = true;
            btn.dataset.originalHtml = btn.innerHTML;
            btn.innerHTML = '<span class="spinner-border spinner-border-sm" role="status"></span>';
        }
    });

    document.body.addEventListener('htmx:afterRequest', function (evt) {
        const btn = evt.detail.elt;
        if (btn.tagName === 'BUTTON' && btn.dataset.originalHtml) {
            btn.disabled = false;
            btn.innerHTML = btn.dataset.originalHtml;
            delete btn.dataset.originalHtml;
        }
    });

    // The API sends the outcome of an action as an htmx event, for errors too
    document.body.addEventListener('xactjobs-message', function (evt) {
        showToast(evt.detail.text, evt.detail.level);
    });

    document.body.addEventListener('htmx:responseError', function (evt) {
        const xhr = evt.detail.xhr;
        if (xhr.getResponseHeader('HX-Trigger')) return; // already shown

        let message = 'The request failed (' + xhr.status + ').';
        try {
            const body = JSON.parse(xhr.responseText);
            if (body && body.message) message = body.message;
        } catch (e) { /* not JSON */ }

        showToast(message, 'danger');
    });

    document.body.addEventListener('htmx:sendError', function () {
        showToast('The server could not be reached.', 'danger');
    });

    // Theme switch (the theme itself is set by xactjobs-theme.js, before the page is drawn)
    document.querySelectorAll('[data-xj-theme]').forEach(function (item) {
        item.addEventListener('click', function () {
            window.xactJobsTheme.set(item.dataset.xjTheme);
        });
    });
    xactJobsShowThemeChoice();

    // Bootstrap's tooltips start only when created (the search's help, in the filters, which htmx never swaps)
    document.querySelectorAll('[data-bs-toggle="tooltip"]').forEach(function (el) {
        new bootstrap.Tooltip(el);
    });

    // Error details modal
    const errorModal = document.getElementById('xj-error-modal');
    if (errorModal) {
        errorModal.addEventListener('show.bs.modal', function (evt) {
            const source = evt.relatedTarget;
            errorModal.querySelector('[data-xj-field="id"]').textContent = source.dataset.jobId || '';
            errorModal.querySelector('[data-xj-field="message"]').textContent = source.dataset.errorMessage || '';
            errorModal.querySelector('[data-xj-field="stack"]').textContent = source.dataset.errorStack || '';
            errorModal.querySelector('[data-xj-section="stack"]').hidden = !source.dataset.errorStack;
        });
    }
});

// The server renders UTC times; show them in the browser's time zone, with the UTC time as the tooltip
function xactJobsLocalizeTimes(root) {
    root.querySelectorAll('time[datetime]').forEach(function (el) {
        const date = new Date(el.getAttribute('datetime'));
        if (isNaN(date)) return;

        el.textContent = xactJobsShortTime(date);
        if (!el.dataset.utc) el.dataset.utc = el.title;
        el.title = date.toLocaleString() + (el.dataset.utc ? ' (' + el.dataset.utc + ')' : '');

        // how long ago, or in how long, next to a table's main time
        if (el.parentElement && el.parentElement.classList.contains('xj-when')) {
            const ago = document.createElement('span');
            ago.className = 'xj-ago';
            ago.textContent = xactJobsRelativeTime(date);
            el.appendChild(ago);
        }
    });
}

// Today's times without the date, and the others with it; the whole time is in the tooltip
function xactJobsShortTime(date) {
    const now = new Date();
    const time = { hour: '2-digit', minute: '2-digit', second: '2-digit' };
    if (date.toDateString() === now.toDateString()) return date.toLocaleTimeString([], time);

    const day = { day: 'numeric', month: 'short' };
    if (date.getFullYear() !== now.getFullYear()) day.year = 'numeric';
    return date.toLocaleDateString([], day) + ', ' + date.toLocaleTimeString([], time);
}

const xactJobsRelativeFormat = new Intl.RelativeTimeFormat('en', { style: 'narrow' });

function xactJobsRelativeTime(date) {
    const seconds = Math.round((date - Date.now()) / 1000);
    const size = Math.abs(seconds);
    if (size < 60) return xactJobsRelativeFormat.format(seconds, 'second');
    if (size < 3600) return xactJobsRelativeFormat.format(Math.trunc(seconds / 60), 'minute');
    if (size < 86400) return xactJobsRelativeFormat.format(Math.trunc(seconds / 3600), 'hour');
    return xactJobsRelativeFormat.format(Math.trunc(seconds / 86400), 'day');
}

// right after htmx swaps content in, before the browser paints it: htmx.onLoad alone runs after the settle delay, so a refreshed
// table showed its UTC times first, and flickered
document.addEventListener('htmx:afterSwap', function (evt) {
    xactJobsLocalizeTimes(evt.detail.target);
});

// the page itself, and content swapped in another way (outerHTML replaces the target)
htmx.onLoad(xactJobsLocalizeTimes);

// Submits a page's filters (_Filters.cshtml), with the browser's time zone, in which the server works out the period's days. The
// filters stay in the URL, and the links carry them to the other pages (FilterLinks)
function xactJobsSubmitFilters(form) {
    const period = form.elements['period'];
    const day = form.elements['day'];

    // the page's own period (on the other pages, it's a hidden field kept as it is)
    if (period && period.tagName === 'SELECT') {
        day.hidden = period.value !== 'day';

        // a day without a date yet: wait for one
        if (period.value === 'day' && !day.value) {
            day.focus();
            return;
        }
    }

    try {
        form.elements['tz'].value = Intl.DateTimeFormat().resolvedOptions().timeZone || '';
    } catch (e) { /* no time zone: UTC */ }

    // without the empty fields in the URL (an empty queue is "All", the default), nor a day that isn't the period's
    Array.from(form.elements).forEach(function (field) {
        if (field.name && (!field.value || (period && field === day && period.value !== 'day'))) field.disabled = true;
    });

    form.submit();
}

// Marks the chosen theme in the switch, and shows its icon on the switch's button
function xactJobsShowThemeChoice() {
    if (!window.xactJobsTheme) return;

    const choice = window.xactJobsTheme.choice();
    const icons = { light: 'bi-sun-fill', dark: 'bi-moon-stars-fill', auto: 'bi-circle-half' };

    document.querySelectorAll('[data-xj-theme]').forEach(function (item) {
        const chosen = item.dataset.xjTheme === choice;
        item.classList.toggle('active', chosen);
        item.setAttribute('aria-pressed', String(chosen));
    });

    document.querySelectorAll('[data-xj-theme-icon]').forEach(function (icon) {
        icon.className = 'bi ' + icons[choice];
    });
}

// A dataset's fill, from a CSS variable, and the gap between the stacked parts, in the card's color
function xactJobsChartColors(variable) {
    const style = getComputedStyle(document.documentElement);
    const fill = style.getPropertyValue(variable).trim();
    return { xjColor: variable, backgroundColor: fill, hoverBackgroundColor: fill, borderColor: style.getPropertyValue('--xj-surface').trim() };
}

// The charts' text and grid lines take the theme's colors: as defaults for the charts the page creates, and set on the ones it
// already has when the theme changes
function xactJobsApplyChartTheme() {
    if (typeof Chart === 'undefined') return;

    const style = getComputedStyle(document.documentElement);
    const text = style.getPropertyValue('--bs-secondary-color').trim();
    const grid = style.getPropertyValue('--bs-border-color-translucent').trim();

    Chart.defaults.color = text;
    Chart.defaults.font.family = getComputedStyle(document.body || document.documentElement).fontFamily;
    Chart.defaults.borderColor = grid;

    Object.values(Chart.instances).forEach(function (chart) {
        chart.data.datasets.forEach(function (dataset) {
            if (dataset.xjColor) Object.assign(dataset, xactJobsChartColors(dataset.xjColor));
        });
        chart.options.color = text;
        chart.options.borderColor = grid;
        Object.values(chart.options.scales || {}).forEach(function (scale) {
            if (scale.ticks) scale.ticks.color = text;
            if (scale.grid) scale.grid.color = grid;
            if (scale.border) scale.border.color = grid;
        });
        if (chart.options.plugins && chart.options.plugins.legend && chart.options.plugins.legend.labels) {
            chart.options.plugins.legend.labels.color = text;
        }
        chart.update('none');
    });
}

xactJobsApplyChartTheme();

document.addEventListener('xactjobs-theme', function () {
    xactJobsShowThemeChoice();
    xactJobsApplyChartTheme();
});

// True while the user is looking at something an automatic refresh would disturb
function xactJobsIsBusy() {
    return !!document.querySelector('.modal.show');
}

function showToast(text, level) {
    const container = document.getElementById('xj-toasts');
    if (!container) return;

    const toast = document.createElement('div');
    toast.className = 'toast align-items-center border-0 text-bg-' + (level || 'secondary');
    toast.setAttribute('role', 'alert');

    const wrapper = document.createElement('div');
    wrapper.className = 'd-flex';

    const body = document.createElement('div');
    body.className = 'toast-body';
    body.textContent = text;

    const close = document.createElement('button');
    close.type = 'button';
    close.className = 'btn-close btn-close-white me-2 m-auto';
    close.setAttribute('data-bs-dismiss', 'toast');

    wrapper.appendChild(body);
    wrapper.appendChild(close);
    toast.appendChild(wrapper);
    container.appendChild(toast);

    toast.addEventListener('hidden.bs.toast', function () { toast.remove(); });
    new bootstrap.Toast(toast, { delay: level === 'danger' ? 8000 : 4000 }).show();
}
