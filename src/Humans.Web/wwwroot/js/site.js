// Shared helpers for views and section scripts: window.Humans.*
// Inline scripts in a view body run before this file loads, so call these from event
// handlers or DOMContentLoaded, never at the top level of a body script.
(function () {
    var chartPromise = null;

    // Antiforgery token from the page's hidden input or <meta>; '' when absent.
    // Pass a selector to read a specific element instead.
    function csrfToken(selector) {
        var el = selector
            ? document.querySelector(selector)
            : document.querySelector('input[name="__RequestVerificationToken"]')
                || document.querySelector('meta[name="__RequestVerificationToken"]');
        return el ? (el.value || el.getAttribute('content') || '') : '';
    }

    // Safe for element text and quoted attribute values.
    function escapeHtml(value) {
        if (value === null || value === undefined) return '';
        return String(value)
            .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
    }

    // fetch() with the antiforgery header. opts.headers merge over the defaults; every other
    // opts key (method, redirect, signal) goes to fetch, so PUT is { method: 'PUT' }.
    // A body-less call sends no Content-Type. Resolves to the Response; callers check .ok.
    function postJson(url, body, opts) {
        opts = opts || {};
        var headers = { RequestVerificationToken: csrfToken() };
        if (body !== undefined) headers['Content-Type'] = 'application/json';
        var init = Object.assign({ method: 'POST', credentials: 'same-origin' }, opts);
        init.headers = Object.assign(headers, opts.headers);
        if (body !== undefined) init.body = JSON.stringify(body);
        return fetch(url, init);
    }

    // Like postJson for form-encoded bodies. data is a FormData, URLSearchParams or plain
    // object; the token goes in the body as well as the header.
    function postForm(url, data, opts) {
        opts = opts || {};
        var body = data;
        if (!(body instanceof FormData) && !(body instanceof URLSearchParams)) {
            body = new URLSearchParams();
            Object.keys(data || {}).forEach(function (key) { body.append(key, data[key]); });
        }
        if (!body.has('__RequestVerificationToken')) body.append('__RequestVerificationToken', csrfToken());
        var init = Object.assign({ method: 'POST', credentials: 'same-origin' }, opts);
        init.headers = Object.assign({ RequestVerificationToken: csrfToken() }, opts.headers);
        init.body = body;
        return fetch(url, init);
    }

    // Loads the pinned Chart.js once and resolves to window.Chart.
    function loadChartJs() {
        if (window.Chart) return Promise.resolve(window.Chart);
        if (!chartPromise) {
            chartPromise = new Promise(function (resolve, reject) {
                var script = document.createElement('script');
                script.src = '/lib/chart.js/4.6.3/chart.umd.min.js';
                script.onload = function () { resolve(window.Chart); };
                script.onerror = function () {
                    chartPromise = null;
                    reject(new Error('Chart.js failed to load'));
                };
                document.head.appendChild(script);
            });
        }
        return chartPromise;
    }

    // Builds a posted list from a human-search picker, including any server-rendered entries.
    function initHumanSelectionList(options) {
        var add = document.getElementById(options.addId);
        if (!add) return;
        var text = document.getElementById('human-search-' + options.instanceKey);
        var hidden = document.getElementById('human-search-hidden-' + options.instanceKey);
        var list = document.getElementById(options.listId);
        var count = options.countId ? document.getElementById(options.countId) : null;
        var submit = options.submitId ? document.getElementById(options.submitId) : null;

        function refresh() {
            if (count) count.textContent = list.children.length;
            if (submit) submit.disabled = list.children.length === 0;
        }
        list.addEventListener('click', function (event) {
            var remove = event.target.closest('.human-selection-remove');
            if (!remove) return;
            remove.closest('li').remove();
            refresh();
        });
        add.addEventListener('click', function () {
            var id = hidden.value;
            if (!id || Array.from(list.querySelectorAll('input')).some(function (input) { return input.value === id; })) return;
            var item = document.createElement('li');
            item.className = 'list-group-item d-flex justify-content-between align-items-center';
            var label = document.createElement('span');
            label.textContent = text.value;
            var input = document.createElement('input');
            input.type = 'hidden';
            input.name = options.fieldName;
            input.value = id;
            var remove = document.createElement('button');
            remove.type = 'button';
            remove.className = 'btn btn-sm btn-outline-secondary human-selection-remove';
            remove.textContent = '✕';
            item.appendChild(label);
            item.appendChild(input);
            item.appendChild(remove);
            list.appendChild(item);
            hidden.value = '';
            text.value = '';
            refresh();
        });
        refresh();
    }

    window.Humans = Object.assign(window.Humans || {}, {
        csrfToken: csrfToken,
        escapeHtml: escapeHtml,
        postJson: postJson,
        postForm: postForm,
        loadChartJs: loadChartJs,
        initHumanSelectionList: initHumanSelectionList
    });
})();

// Cookie consent banner
(function () {
    var banner = document.getElementById('cookieConsent');
    if (banner && !document.cookie.split(';').some(function (c) { return c.trim().startsWith('cookieConsent='); })) {
        banner.style.display = 'block';
    }

    var acceptBtn = document.getElementById('cookieAcceptBtn');
    if (acceptBtn) {
        acceptBtn.addEventListener('click', function () {
            var expires = new Date();
            expires.setFullYear(expires.getFullYear() + 1);
            document.cookie = 'cookieConsent=accepted; expires=' + expires.toUTCString() + '; path=/; SameSite=Lax';
            banner.style.display = 'none';
        });
    }
})();

// Generic confirmation handler for [data-confirm] attributes on non-form elements (links, buttons)
document.addEventListener('click', function (e) {
    var target = e.target.closest('[data-confirm]');
    if (target && target.tagName !== 'FORM' && !target.closest('form[data-confirm]')) {
        if (!confirm(target.getAttribute('data-confirm'))) {
            e.preventDefault();
            e.stopPropagation();
        }
    }
});

// Confirmation handler for forms with [data-confirm]
document.addEventListener('submit', function (e) {
    var form = e.target.closest('form[data-confirm]');
    if (form) {
        if (!confirm(form.getAttribute('data-confirm'))) {
            e.preventDefault();
            e.stopPropagation();
        }
    }
});

// Auto-submit forms when a .js-auto-submit element changes
document.addEventListener('change', function (e) {
    if (e.target.closest('.js-auto-submit') && e.target.form) {
        e.target.form.submit();
    }
});

// Clickable table rows via [data-href]
document.addEventListener('click', function (e) {
    if (e.defaultPrevented || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
    if (e.target.closest('a, button, input, select, textarea, label, summary, [role="button"], [role="link"], [contenteditable]')) return;
    var row = e.target.closest('tr[data-href]');
    if (row) {
        window.location = row.getAttribute('data-href');
    }
});

// Declarative client-side table sorting.
// Add data-sortable-table to a table and data-sort / data-sort-col / data-sort-key
// to header cells. Cell data-sort-value/data-value or row data-* values override text.
(function () {
    function textForSort(value) {
        return (value || '').trim();
    }

    function numberForSort(value) {
        var normalized = textForSort(value).replace(/[,%\s€]/g, '');
        var parsed = normalized === '' ? NaN : Number(normalized);
        return Number.isFinite(parsed) ? parsed : null;
    }

    function valueFromRow(row, columnIndex, key) {
        if (key && row.dataset && row.dataset[key] !== undefined) {
            return row.dataset[key];
        }

        var cell = row.cells[columnIndex];
        if (!cell) return '';
        return cell.dataset.sortValue || cell.dataset.value || cell.textContent || '';
    }

    function compareValues(a, b, sortType) {
        var aNumber = numberForSort(a);
        var bNumber = numberForSort(b);
        var numeric = sortType === 'number';

        if (numeric) {
            return (aNumber || 0) - (bNumber || 0);
        }

        return textForSort(a).localeCompare(textForSort(b));
    }

    document.querySelectorAll('table[data-sortable-table]').forEach(function (table) {
        var tbody = table.tBodies[0];
        if (!tbody) return;

        var headers = table.querySelectorAll('th[data-sort], th[data-sort-col], th[data-sort-key]');
        headers.forEach(function (th) {
            th.classList.add('sortable-table-header');
            // A button inside the header keeps the cell a column header for screen readers (a role on the
            // th itself would replace that), and gives Enter/Space and focus for free.
            var button = document.createElement('button');
            button.type = 'button';
            button.className = 'sortable-table-button';
            while (th.firstChild) button.appendChild(th.firstChild);
            th.appendChild(button);

            function sort() {
                var columnIndex = th.dataset.sortCol !== undefined
                    ? parseInt(th.dataset.sortCol, 10)
                    : Array.prototype.indexOf.call(th.parentElement.children, th);
                if (isNaN(columnIndex) || columnIndex < 0) return;

                var key = th.dataset.sortKey;
                var sortType = th.dataset.sortType || 'auto';
                var nextDirection = th.getAttribute('data-sort-dir') === 'asc' ? 'desc' : 'asc';
                var directionMultiplier = nextDirection === 'asc' ? 1 : -1;

                headers.forEach(function (header) {
                    header.removeAttribute('data-sort-dir');
                    header.setAttribute('aria-sort', 'none');
                    header.classList.remove('sort-asc', 'sort-desc');
                    var indicator = header.querySelector('.sort-indicator');
                    if (indicator) indicator.textContent = '';
                });

                th.setAttribute('data-sort-dir', nextDirection);
                th.setAttribute('aria-sort', nextDirection === 'asc' ? 'ascending' : 'descending');
                th.classList.add(nextDirection === 'asc' ? 'sort-asc' : 'sort-desc');
                var activeIndicator = th.querySelector('.sort-indicator');
                if (activeIndicator) activeIndicator.textContent = nextDirection === 'asc' ? ' ▲' : ' ▼';

                // A _Table detail row (data-table-detail) is not sorted itself: it follows its row.
                var rows = Array.from(tbody.rows).filter(function (row) { return !row.hasAttribute('data-table-detail') && !row.hasAttribute('data-table-empty'); });
                var details = new Map();
                rows.forEach(function (row) {
                    var next = row.nextElementSibling;
                    if (next && next.hasAttribute('data-table-detail')) details.set(row, next);
                });
                // Blank cells (a null amount or date) don't make a numeric column sort as text.
                var comparisonType = sortType === 'auto'
                    ? (rows.every(function (row) {
                        var value = valueFromRow(row, columnIndex, key);
                        return textForSort(value) === '' || numberForSort(value) !== null;
                    }) && rows.some(function (row) {
                        return numberForSort(valueFromRow(row, columnIndex, key)) !== null;
                    }) ? 'number' : 'text')
                    : sortType;
                rows.sort(function (a, b) {
                    var aValue = valueFromRow(a, columnIndex, key);
                    var bValue = valueFromRow(b, columnIndex, key);
                    return compareValues(aValue, bValue, comparisonType) * directionMultiplier;
                });

                rows.forEach(function (row) {
                    tbody.appendChild(row);
                    if (details.has(row)) tbody.appendChild(details.get(row));
                });
            }

            button.addEventListener('click', sort);
        });
    });
})();

// Declarative client-side table filtering (companion to data-sortable-table).
// _Table.cshtml emits a .table-component wrapper; inside it:
//   input[data-table-search]      — global contains-search across all cells
//   [data-filter-col="<index>"]   — per-column filter (input = contains, select = exact)
// Selects rendered with no options are auto-populated from distinct column values.
(function () {
    function norm(value) {
        return (value || '').trim().toLowerCase();
    }

    // _Table helper rows: a detail row shows and hides with the row above it; a group
    // heading hides when every row under it is hidden.
    function isHelperRow(row) {
        return row.hasAttribute('data-table-detail') || row.hasAttribute('data-table-group')
            || row.hasAttribute('data-table-empty');
    }

    function applyFilters(table, search, filters, noMatches) {
        var term = norm(search && search.value);
        var rows = Array.from(table.tBodies[0].rows);
        var total = 0;
        var matches = 0;
        rows.forEach(function (row) {
            if (isHelperRow(row)) return;
            total++;
            var visible = !term || norm(row.textContent).indexOf(term) !== -1;
            filters.forEach(function (filter) {
                if (!visible) return;
                var wanted = norm(filter.input.value);
                if (!wanted) return;
                var cell = row.cells[filter.col];
                var text = norm(cell && cell.textContent);
                visible = filter.exact ? text === wanted : text.indexOf(wanted) !== -1;
            });
            row.style.display = visible ? '' : 'none';
            if (visible) matches++;
        });
        var heading = null;
        var headingVisible = false;
        rows.forEach(function (row) {
            if (row.hasAttribute('data-table-detail')) {
                row.style.display = row.previousElementSibling.style.display;
            } else if (row.hasAttribute('data-table-group')) {
                if (heading) heading.style.display = headingVisible ? '' : 'none';
                heading = row;
                headingVisible = false;
            } else if (!isHelperRow(row) && row.style.display !== 'none') {
                headingVisible = true;
            }
        });
        if (heading) heading.style.display = headingVisible ? '' : 'none';
        if (noMatches) noMatches.hidden = total === 0 || matches > 0;
    }

    document.querySelectorAll('.table-component').forEach(function (root) {
        var table = root.querySelector('table');
        if (!table || !table.tBodies[0]) return;

        var search = root.querySelector('input[data-table-search]');
        var noMatches = root.querySelector(':scope > [data-table-no-matches]');
        var filters = [];

        root.querySelectorAll('[data-filter-col]').forEach(function (input) {
            var col = parseInt(input.dataset.filterCol, 10);
            if (isNaN(col)) return;
            var exact = input.tagName === 'SELECT';

            if (exact && input.options.length <= 1) {
                var seen = new Set();
                Array.from(table.tBodies[0].rows).forEach(function (row) {
                    if (isHelperRow(row)) return;
                    var text = (row.cells[col] ? row.cells[col].textContent : '').trim();
                    if (text && text !== '—' && !seen.has(text)) {
                        seen.add(text);
                        var option = document.createElement('option');
                        option.value = text;
                        option.textContent = text;
                        input.appendChild(option);
                    }
                });
            }

            filters.push({ input: input, col: col, exact: exact });
            input.addEventListener(exact ? 'change' : 'input', function () {
                applyFilters(table, search, filters, noMatches);
            });
        });

        if (search) {
            var debounce;
            search.addEventListener('input', function () {
                clearTimeout(debounce);
                debounce = setTimeout(function () { applyFilters(table, search, filters, noMatches); }, 150);
            });
        }
    });
})();

// Timezone detection — send browser IANA timezone whenever the server session lacks one
// (the layout renders <meta name="tz-needed">), so an expired session is repopulated.
(function () {
    try {
        var tz = Intl.DateTimeFormat().resolvedOptions().timeZone;
        if (tz && document.querySelector('meta[name="tz-needed"]')) {
            fetch('/api/timezone', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ timeZone: tz })
            }).then(function (response) {
                if (!response.ok) console.warn('Browser timezone report refused:', response.status);
            }).catch(function () {
                console.warn('Browser timezone report failed');
            });
        }
    } catch (_) { /* Intl not supported — fall back to server default */ }
})();

// Notification bell popup
(function () {
    var wrapper = document.getElementById('notificationBellWrapper');
    var btn = document.getElementById('notificationBellBtn');
    var popup = document.getElementById('notificationPopup');
    if (!wrapper || !btn || !popup) return;

    var isOpen = false;
    var popupRequestVersion = 0;

    function openPopup() {
        popup.hidden = false;
        if (closeBtn) closeBtn.focus();
        btn.setAttribute('aria-expanded', 'true');
        isOpen = true;
        refreshPopup(false);
    }

    function refreshPopup(afterReceipt) {
        var requestVersion = ++popupRequestVersion;
        var content = document.getElementById('notificationPopupContent');
        if (content) content.innerHTML = '<div class="text-center py-3 text-muted"><i class="fa-solid fa-spinner fa-spin"></i></div>';
        fetch('/Notifications/Popup', { redirect: 'error' })
            .then(function (r) {
                if (!r.ok) throw new Error(r.status);
                return r.text();
            })
            .then(function (html) {
                if (requestVersion !== popupRequestVersion || !content || (!isOpen && !afterReceipt)) return;
                content.innerHTML = html;
                var badge = document.getElementById('notificationBadge');
                var update = document.getElementById('notificationPopupBadge');
                if (badge && update) badge.replaceChildren(update.content);
                bindReceipts(popup);
            })
            .catch(function () {
                if (!isOpen || requestVersion !== popupRequestVersion) return;
                if (content) {
                    content.innerHTML = '<div class="text-center py-3 text-muted"><i class="fa-solid fa-bell text-muted mb-2" style="font-size:1.5rem"></i><p class="mb-0 small"></p></div>';
                    content.querySelector('p').textContent = btn.getAttribute('data-load-error') || '';
                }
            });
    }

    function closePopup() {
        popup.hidden = true;
        btn.setAttribute('aria-expanded', 'false');
        isOpen = false;
        btn.focus();
    }

    var closeBtn = document.getElementById('notificationPopupClose');
    if (closeBtn) closeBtn.addEventListener('click', closePopup);

    function bindReceipts(container) {
        if (!container) return;
        var buttons = container.querySelectorAll('[data-mark-read]');
        function setPending(pending) {
            buttons.forEach(function (button) { button.disabled = pending; });
        }
        buttons.forEach(function (markBtn) {
            markBtn.addEventListener('click', function (e) {
                e.preventDefault();
                if (markBtn.disabled) return;
                var form = markBtn.closest('form');
                var version = popupRequestVersion;
                setPending(true);
                fetch(form.action, {
                    method: 'POST',
                    redirect: 'error',
                    headers: { 'X-Requested-With': 'XMLHttpRequest' },
                    body: new FormData(form)
                }).then(function (r) {
                    if (!r.ok) throw new Error(r.status);
                    // A newer arrival may still be unread. Only the server knows the new count.
                    if (container === popup && (!document.getElementById('notificationInboxBody') || (isOpen && version !== popupRequestVersion))) {
                        if (isOpen && version === popupRequestVersion && closeBtn) closeBtn.focus();
                        refreshPopup(true);
                        return;
                    }
                    window.location.reload();
                }).catch(function () {
                    showToast(markBtn.getAttribute('data-error') || '', 'danger');
                }).finally(function () {
                    setPending(false);
                });
            });
        });
    }

    bindReceipts(document.getElementById('notificationInboxBody'));

    btn.addEventListener('click', function (e) {
        e.stopPropagation();
        if (isOpen) closePopup(); else openPopup();
    });

    // Close on outside click
    document.addEventListener('click', function (e) {
        if (isOpen && !wrapper.contains(e.target)) closePopup();
    });

    // Close on Esc
    document.addEventListener('keydown', function (e) {
        if (isOpen && e.key === 'Escape') {
            e.preventDefault();
            closePopup();
        }
    });

    // Keyboard navigation for rows
    popup.addEventListener('keydown', function (e) {
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            var rows = Array.from(popup.querySelectorAll('.notification-row'));
            var current = document.activeElement ? document.activeElement.closest('.notification-row') : null;
            var idx = current ? rows.indexOf(current) : -1;
            var next = e.key === 'ArrowDown' ? idx + 1 : idx - 1;
            if (next >= 0 && next < rows.length) {
                var btn2 = rows[next].querySelector('a, button');
                if (btn2) btn2.focus();
                e.preventDefault();
            }
        }
    });
})();

// Show a Bootstrap toast notification
// Usage: showToast('Success!', 'success') or showToast('Error!', 'danger')
function showToast(message, type) {
    type = type || 'success';
    var container = document.getElementById('toastContainer');
    if (!container) return;
    var iconClass = type === 'success' ? 'fa-check-circle text-success' : 'fa-exclamation-circle text-danger';
    var toastEl = document.createElement('div');
    toastEl.className = 'toast align-items-center border-0';
    toastEl.setAttribute('role', 'alert');
    toastEl.setAttribute('aria-live', 'assertive');
    toastEl.setAttribute('aria-atomic', 'true');
    var wrapper = document.createElement('div');
    wrapper.className = 'd-flex';
    var body = document.createElement('div');
    body.className = 'toast-body';
    var icon = document.createElement('i');
    icon.className = 'fa-solid ' + iconClass + ' me-2';
    body.appendChild(icon);
    body.appendChild(document.createTextNode(message));
    wrapper.appendChild(body);
    var closeBtn = document.createElement('button');
    closeBtn.type = 'button';
    closeBtn.className = 'btn-close me-2 m-auto';
    closeBtn.setAttribute('data-bs-dismiss', 'toast');
    closeBtn.setAttribute('aria-label', container.dataset.closeLabel);
    wrapper.appendChild(closeBtn);
    toastEl.appendChild(wrapper);
    container.appendChild(toastEl);
    var toast = new bootstrap.Toast(toastEl, { delay: 4000 });
    toast.show();
    toastEl.addEventListener('hidden.bs.toast', function () { toastEl.remove(); });
}

// Initialize Bootstrap tooltips for any element with data-bs-toggle="tooltip"
(function () {
    if (typeof bootstrap === 'undefined' || !bootstrap.Tooltip) return;
    document.querySelectorAll('[data-bs-toggle="tooltip"]').forEach(function (el) {
        new bootstrap.Tooltip(el);
    });
})();

// Copy to clipboard: <button data-copy="#sourceId" data-copied="Toast text">.
// Source is read as .value for inputs/textareas, otherwise textContent; data-copied is optional.
document.addEventListener('click', function (e) {
    var trigger = e.target.closest('[data-copy]');
    if (!trigger) return;
    var source = document.querySelector(trigger.getAttribute('data-copy'));
    if (!source) return;
    function copyFailed() {
        console.warn('Clipboard copy failed');
        var container = document.getElementById('toastContainer');
        if (container) showToast(container.dataset.copyError, 'danger');
    }
    if (!navigator.clipboard || typeof navigator.clipboard.writeText !== 'function') {
        copyFailed();
        return;
    }
    var isField = source.tagName === 'INPUT' || source.tagName === 'TEXTAREA';
    try {
        navigator.clipboard.writeText((isField ? source.value : source.textContent) || '').then(function () {
            var message = trigger.getAttribute('data-copied');
            if (message) showToast(message);
        }).catch(copyFailed);
    } catch {
        copyFailed();
    }
});

// Human profile popover (lazy-loaded on first hover or keyboard focus)
(function () {
    var cache = {};
    function initializePopover(e) {
        // Document-level mouseenter bubbles up with e.target === document
        // for cursor entries that don't land on an Element; guard so
        // calling .closest() on a non-Element doesn't throw.
        if (!e.target || typeof e.target.closest !== 'function') return;
        // Public-popover variant (#771) serves a reduced partial to anonymous
        // viewers on public team pages. The full popover is preferred when
        // both attributes are present (e.g. logged-in admin previewing).
        var el = e.target.closest('[data-human-popover], [data-human-popover-public]');
        if (!el || el._popoverInit) return;
        el._popoverInit = true;

        var userId = el.getAttribute('data-user-id');
        if (!userId) return;

        var isPublic = !el.hasAttribute('data-human-popover')
            && el.hasAttribute('data-human-popover-public');
        var endpoint = isPublic
            ? '/Profile/' + userId + '/PublicPopover'
            : '/Profile/' + userId + '/Popover';
        var cacheKey = (isPublic ? 'public:' : 'full:') + userId;

        var popover = new bootstrap.Popover(el, {
            trigger: 'hover focus',
            placement: 'auto',
            html: true,
            content: '<div class="text-center p-2"><div class="spinner-border spinner-border-sm"></div></div>',
            sanitize: false
        });
        popover.show();

        if (cache[cacheKey]) {
            popover.setContent({ '.popover-body': cache[cacheKey] });
        } else {
            fetch(endpoint, { redirect: 'error' })
                .then(function (r) {
                    // 404 from PublicPopover means "no public role" — suppress
                    // the spinner tooltip instead of showing an error.
                    if (r.status === 404) {
                        popover.dispose();
                        return null;
                    }
                    if (!r.ok) throw new Error(r.status);
                    return r.text();
                })
                .then(function (html) {
                    if (html) {
                        cache[cacheKey] = html;
                        popover.setContent({ '.popover-body': html });
                    }
                })
                .catch(function () {
                    // A failed load must not leave a permanent spinner or block a later hover or focus.
                    popover.dispose();
                    el._popoverInit = false;
                });
        }
    }
    document.addEventListener('mouseenter', initializePopover, true);
    document.addEventListener('focusin', initializePopover);
})();

// Admin sidebar (a horizontal strip of group rows on mobile) and group tabs.
// Horizontal scroll affordances per row: data-scroll-start/end on the row
// wrapper drives the edge fades in admin-shell.css, plus mouse drag-to-scroll.
(function () {
    var sidebar = document.querySelector('body.admin-shell .sidebar');
    if (!sidebar) return;

    // ── Horizontal scroll affordances ─────────────────────────────────
    // Mouse drag-to-scroll: native overflow-x:auto handles touch panning on
    // real phones, but a mouse (or DevTools mobile emulation without touch
    // sim) can't drag-scroll without JS. Threshold is 5px so a tiny jitter
    // during a click doesn't suppress navigation.
    function attachHScroll(wrapper, scroll) {
        function update() {
            var atStart = scroll.scrollLeft <= 1;
            var atEnd = scroll.scrollLeft + scroll.clientWidth >= scroll.scrollWidth - 1;
            wrapper.dataset.scrollStart = atStart ? 'true' : 'false';
            wrapper.dataset.scrollEnd = atEnd ? 'true' : 'false';
        }

        scroll.addEventListener('scroll', update, { passive: true });
        window.addEventListener('resize', update);

        var dragStartX = 0;
        var dragStartScroll = 0;
        var dragMoved = 0;
        var dragging = false;

        scroll.addEventListener('mousedown', function (e) {
            if (e.button !== 0) return;
            dragging = true;
            dragStartX = e.pageX;
            dragStartScroll = scroll.scrollLeft;
            dragMoved = 0;
            scroll.style.cursor = 'grabbing';
            scroll.style.userSelect = 'none';
        });

        document.addEventListener('mousemove', function (e) {
            if (!dragging) return;
            var dx = e.pageX - dragStartX;
            if (Math.abs(dx) > Math.abs(dragMoved)) dragMoved = dx;
            scroll.scrollLeft = dragStartScroll - dx;
        });

        function endDrag() {
            if (!dragging) return;
            dragging = false;
            scroll.style.cursor = '';
            scroll.style.userSelect = '';
        }
        document.addEventListener('mouseup', endDrag);
        scroll.addEventListener('mouseleave', endDrag);

        // Suppress the click that follows a real drag, so dragging across a
        // nav link doesn't accidentally navigate.
        scroll.addEventListener('click', function (e) {
            if (Math.abs(dragMoved) > 5) {
                e.preventDefault();
                e.stopPropagation();
                dragMoved = 0;
            }
        }, true);

        update();
        return update;
    }

    var rowsWrap = sidebar.querySelector('.sidebar-rows-wrap');
    var rows = sidebar.querySelector('.sidebar-rows');
    if (rowsWrap && rows) attachHScroll(rowsWrap, rows);
    var tabsWrap = document.querySelector('body.admin-shell .admin-tabs-wrap');
    var tabs = tabsWrap && tabsWrap.querySelector('.admin-tabs');
    if (tabs) attachHScroll(tabsWrap, tabs);

    // Bring the active row (mobile strip) and tab into view if off-screen.
    var horizontal = window.matchMedia('(max-width: 767.98px)');
    [horizontal.matches ? rows && rows.querySelector('a.active') : null, tabs && tabs.querySelector('a.active')]
        .forEach(function (el) {
            if (!el) return;
            var row = el.parentElement;
            var prev = row.style.scrollBehavior;
            row.style.scrollBehavior = 'auto';
            row.scrollLeft = el.offsetLeft - (row.clientWidth - el.offsetWidth) / 2;
            row.style.scrollBehavior = prev;
        });
})();

// Member top nav (site.css: <900px the links become a horizontal scrolling
// strip with a mask-image edge fade — no hamburger). Same active-into-view
// contract as the admin sidebar/tabs strip above, plus a fix for dropdowns
// (the Events menu) nested inside the strip: Bootstrap positions a navbar
// dropdown-menu absolute with no Popper, so the strip's overflow-x clips it.
// Escape that by switching it to position:fixed while open.
(function () {
    var scroller = document.querySelector('.navbar-links');
    if (!scroller) return;

    // Edge fade only when the links actually overflow the strip.
    function updateOverflow() {
        scroller.classList.toggle('is-overflowing', scroller.scrollWidth > scroller.clientWidth + 1);
    }
    updateOverflow();
    if (window.ResizeObserver) {
        new ResizeObserver(updateOverflow).observe(scroller);
    } else {
        window.addEventListener('resize', updateOverflow);
    }

    var active = scroller.querySelector('.nav-link.active');
    if (active) {
        var prevBehavior = scroller.style.scrollBehavior;
        scroller.style.scrollBehavior = 'auto';
        // Rect diff, not offsetLeft: .navbar-links isn't the links' offsetParent.
        var linkRect = active.getBoundingClientRect();
        scroller.scrollLeft += linkRect.left - scroller.getBoundingClientRect().left
            - (scroller.clientWidth - linkRect.width) / 2;
        scroller.style.scrollBehavior = prevBehavior;
    }

    scroller.querySelectorAll('.dropdown').forEach(function (dropdown) {
        var toggle = dropdown.querySelector('.dropdown-toggle');
        var menu = dropdown.querySelector('.dropdown-menu');
        if (!toggle || !menu) return;

        dropdown.addEventListener('show.bs.dropdown', function () {
            scroller.classList.add('dropdown-open');
            var rect = toggle.getBoundingClientRect();
            menu.style.position = 'fixed';
            menu.style.top = rect.bottom + 'px';
            menu.style.left = rect.left + 'px';
            menu.style.right = 'auto';
        });

        // The menu isn't rendered (so has no measurable width) until it's shown —
        // clamp it back on screen now that it does, for a toggle near the edge.
        dropdown.addEventListener('shown.bs.dropdown', function () {
            var maxLeft = Math.max(8, window.innerWidth - menu.offsetWidth - 8);
            menu.style.left = Math.max(8, Math.min(parseFloat(menu.style.left), maxLeft)) + 'px';
        });

        dropdown.addEventListener('hidden.bs.dropdown', function () {
            scroller.classList.remove('dropdown-open');
            menu.style.position = '';
            menu.style.top = '';
            menu.style.left = '';
            menu.style.right = '';
        });
    });
})();

// Expand/collapse compressed date ranges in _BuildStrikeRotaTable.
// Used by /Shifts/Index and /OnboardingWidget/Shifts; no-op elsewhere.
(function () {
    document.querySelectorAll('.shift-range-header').forEach(function (el) {
        el.addEventListener('click', function () {
            var rangeKey = this.getAttribute('data-range');
            var icon = this.querySelector('.range-icon');
            var rows = document.querySelectorAll('.range-detail-' + rangeKey);
            if (rows.length === 0) return;
            var expanding = rows[0].classList.contains('d-none');
            rows.forEach(function (row) { row.classList.toggle('d-none', !expanding); });
            if (icon) {
                icon.classList.toggle('fa-chevron-right', !expanding);
                icon.classList.toggle('fa-chevron-down', expanding);
            }
        });
    });
})();

// Act-in-place tables (TableModel .ActInPlace()): a POST form inside table[data-act-in-place]
// posts in the background; when the action redirects back to this page, only that table's rows
// are swapped in, so scroll, client sort and filters survive, and the layout's TempData alerts
// show as toasts. Rule: once the POST is sent it is never sent again, on any path, since a
// failure can't prove the action didn't run. A redirect elsewhere navigates there (a GET) and
// carries the alerts over, since the background request already consumed them; an answer that
// didn't redirect (error page, re-rendered form) is rendered as it came; a network failure or an
// answer that can't be shown reloads this page and says the outcome is unknown.
(function () {
    var flashKey = 'humans:act-in-place-flash';

    function alertsIn(doc) {
        return Array.prototype.map.call(doc.querySelectorAll('[data-temp-data-alert]'), function (alert) {
            return { message: alert.textContent.trim(), type: alert.classList.contains('alert-danger') ? 'danger' : 'success' };
        });
    }

    function showAlerts(alerts) {
        alerts.forEach(function (alert) { showToast(alert.message, alert.type); });
    }

    try {
        var carried = sessionStorage.getItem(flashKey);
        if (carried) {
            sessionStorage.removeItem(flashKey);
            showAlerts(JSON.parse(carried));
        }
    } catch (_) { /* storage blocked: nothing was carried */ }

    function navigate(url, alerts) {
        try {
            if (alerts.length) sessionStorage.setItem(flashKey, JSON.stringify(alerts));
        } catch (_) { /* storage blocked: the page still shows the action's result */ }
        // Assigning this page's own URL with a #fragment is only a fragment jump, not a reload.
        if (url.split('#')[0] === window.location.href.split('#')[0]) window.location.reload();
        else window.location.assign(url);
    }

    function reloadUnknown(table) {
        navigate(window.location.href, [{ message: table.getAttribute('data-act-in-place'), type: 'danger' }]);
    }

    // The POST answered without a redirect: show that page as the browser would have. The URL
    // stays this page's, so a reload is a GET, not a second POST.
    function renderAnswer(response, table) {
        var type = response.headers.get('content-type') || '';
        if (type.indexOf('text/html') < 0) {
            reloadUnknown(table);
            return;
        }
        return response.text().then(function (html) {
            document.open();
            document.write(html);
            document.close();
        });
    }

    function readHtml(response) {
        var type = response.headers.get('content-type') || '';
        if (!response.ok || type.indexOf('text/html') < 0) return Promise.resolve(null);
        return response.text().then(function (html) { return new DOMParser().parseFromString(html, 'text/html'); });
    }

    function formKey(form) {
        return form.action + '?' + Array.prototype.map.call(form.querySelectorAll('input[type="hidden"]'), function (input) {
            return input.name === '__RequestVerificationToken' ? '' : input.name + '=' + input.value;
        }).join('&');
    }

    // Row positions count only the table's own rows: not _Table detail rows or group headings.
    function visibleRows(tbody) {
        return Array.prototype.filter.call(tbody.rows, function (row) {
            return row.style.display !== 'none' && !row.hasAttribute('data-table-detail') && !row.hasAttribute('data-table-group');
        });
    }

    // The tbody row a form acts for; a form in a detail row (or a table nested in one) acts for the row above it.
    function actedRow(tbody, form) {
        var row = form.closest('tr');
        while (row && row.parentElement !== tbody) row = row.parentElement.closest('tr');
        return row && row.hasAttribute('data-table-detail') ? row.previousElementSibling : row;
    }

    function tooltips(scope, make) {
        if (typeof bootstrap === 'undefined' || !bootstrap.Tooltip) return;
        scope.querySelectorAll('[data-bs-toggle="tooltip"]').forEach(function (el) {
            if (make) new bootstrap.Tooltip(el);
            else if (bootstrap.Tooltip.getInstance(el)) bootstrap.Tooltip.getInstance(el).dispose();
        });
    }

    // A table with an id matches only by id; one without matches by position among the id-less
    // act-in-place tables, and only when both pages have the same number of them.
    function freshTable(table, doc) {
        if (table.id) return doc.getElementById(table.id);
        var selector = 'table[data-act-in-place]:not([id])';
        var mine = document.querySelectorAll(selector);
        var theirs = doc.querySelectorAll(selector);
        if (mine.length !== theirs.length) return null;
        return theirs[Array.prototype.indexOf.call(mine, table)] || null;
    }

    // Swaps the fresh rows (and footer) into the table; false when the response has no such table.
    // job.key/job.index say which row acted, captured at submit time (its form may be gone by now).
    function swapRows(table, doc, job) {
        var fresh = freshTable(table, doc);
        var tbody = table.tBodies[0];
        if (!fresh || fresh.tagName !== 'TABLE' || !fresh.tBodies[0] || !tbody) return false;

        // Only move focus if the swap would destroy it, and only on the last queued swap, so a
        // user already acting on another row (or typing in a filter) isn't pulled back.
        var active = document.activeElement;
        var restoreFocus = (!active || active === document.body || tbody.contains(active))
            && table._actInPlaceQueue.length === 0;
        tooltips(tbody, false);
        tbody.innerHTML = fresh.tBodies[0].innerHTML;
        table.deleteTFoot();
        if (fresh.tFoot) table.appendChild(document.importNode(fresh.tFoot, true));
        tooltips(tbody, true);

        // Re-apply the client sort (one click on the active header, pre-flipped) and filters.
        var sorted = table.querySelector('th[data-sort-dir]');
        var sortButton = sorted && sorted.querySelector('.sortable-table-button');
        if (sortButton) {
            sorted.setAttribute('data-sort-dir', sorted.getAttribute('data-sort-dir') === 'asc' ? 'desc' : 'asc');
            sortButton.click();
        }
        var root = table.closest('.table-component') || table;
        var filter = root.querySelector('[data-filter-col]');
        var search = root.querySelector('input[data-table-search]');
        if (filter) filter.dispatchEvent(new Event(filter.tagName === 'SELECT' ? 'change' : 'input'));
        else if (search && search.value) search.dispatchEvent(new Event('input'));

        // A form acted from a row's collapsed part (its detail row, or a phone card's detail cell)
        // reopens everything that row's toggle opens, so its result shows.
        var same = Array.prototype.find.call(tbody.querySelectorAll('form'), function (candidate) {
            return formKey(candidate) === job.key;
        });
        var collapsed = same && same.closest('tr[data-table-detail], td.collapse');
        if (collapsed) {
            var toggle = collapsed.id
                ? tbody.querySelector('[aria-controls="' + collapsed.id + '"]')
                : collapsed.closest('tr').querySelector('.table-detail-toggle [data-bs-toggle="collapse"]');
            var opened = toggle ? tbody.querySelectorAll(toggle.getAttribute('data-bs-target')) : [collapsed];
            Array.prototype.forEach.call(opened, function (part) { part.classList.add('show'); });
            if (toggle) toggle.setAttribute('aria-expanded', 'true');
        }

        // Pending rows stay disabled across the swap.
        Array.prototype.forEach.call(tbody.querySelectorAll('form'), function (candidate) {
            var key = formKey(candidate);
            if (!table._actInPlaceQueue.some(function (queued) { return queued.key === key; })) return;
            candidate.querySelectorAll('button, input[type="submit"]').forEach(function (b) { b.disabled = true; });
        });
        if (!restoreFocus) return true;

        // Keyboard users land on the same row's form if it survived, else the row now in its place.
        var rows = visibleRows(tbody);
        var row = rows[Math.min(job.index, rows.length - 1)];
        var target = (same && same.querySelector('button, input[type="submit"]'))
            || (row && row.querySelector('a, button, input, select, textarea'));
        if (!target) {
            table.setAttribute('tabindex', '-1');
            target = table;
        }
        target.focus({ preventScroll: true });
        return true;
    }

    document.addEventListener('submit', function (e) {
        var form = e.target;
        var table = form.closest('table[data-act-in-place]');
        if (e.defaultPrevented || !table) return;
        var submitter = e.submitter || null;
        // A submitter's formaction/formmethod/formtarget override the form's; the IDL getters
        // don't fall back to the form, so read the attributes.
        var method = ((submitter && submitter.getAttribute('formmethod')) || form.method).toLowerCase();
        var target = (submitter && submitter.getAttribute('formtarget')) || form.target;
        if (method !== 'post' || target || form.querySelector('input[type="file"]')) return;

        e.preventDefault();
        var key = formKey(form);
        var queue = table._actInPlaceQueue || (table._actInPlaceQueue = []);
        var queued = table._actInPlaceCurrent === key || queue.some(function (job) { return job.key === key; });
        if (queued) return;
        if (submitter) submitter.disabled = true;
        var data = new FormData(form);
        if (submitter && submitter.name) data.append(submitter.name, submitter.value);
        queue.push({
            key: key,
            index: Math.max(0, visibleRows(table.tBodies[0]).indexOf(actedRow(table.tBodies[0], form))),
            action: submitter && submitter.hasAttribute('formaction') ? submitter.formAction : form.action,
            data: data
        });
        if (!table._actInPlaceCurrent) runNext(table);
    });

    // One action at a time per table: every answer replaces the whole tbody, so a later submit
    // waits its turn instead of racing an older snapshot over a newer one. Once a fallback
    // leaves the page, the queued actions are dropped unsent; the reloaded page shows the truth.
    function runNext(table) {
        var job = table._actInPlaceQueue.shift();
        table._actInPlaceCurrent = job ? job.key : null;
        if (job) send(table, job);
    }

    function send(table, job) {
        Humans.postForm(job.action, job.data).then(function (response) {
            if (!response.redirected) return renderAnswer(response, table);
            return readHtml(response).then(function (doc) {
                var alerts = doc ? alertsIn(doc) : [];
                var landed = new URL(response.url);
                if (!doc || landed.pathname !== window.location.pathname) {
                    navigate(response.url, alerts);
                    return;
                }
                // Same page, other query (a redirect that drops sort/filter): re-read the page as viewed.
                var current = landed.search === window.location.search
                    ? Promise.resolve(doc)
                    : fetch(window.location.href, { credentials: 'same-origin' }).then(function (r) {
                        return r.redirected ? null : readHtml(r);
                    });
                return current.then(function (viewed) {
                    if (viewed && swapRows(table, viewed, job)) {
                        showAlerts(alerts);
                        runNext(table);
                    } else {
                        navigate(window.location.href, alerts);
                    }
                });
            });
        }).catch(function () {
            reloadUnknown(table);
        });
    }
})();

// Ties each validation message (asp-validation-for) to its field, so a screen reader reads the error when the
// field gets focus, and marks fields the server rejected as invalid. _ValidationScriptsPartial keeps aria-invalid current
// client-side once it runs.
(function () {
    document.querySelectorAll('[data-valmsg-for]').forEach(function (message) {
        var scope = message.closest('form') || document;
        var field = Array.prototype.find.call(scope.querySelectorAll('[name]'), function (candidate) {
            return candidate.getAttribute('name') === message.dataset.valmsgFor;
        });
        if (!field) return;
        if (!message.id) message.id = (field.id || message.dataset.valmsgFor.replace(/[^\w-]/g, '_')) + '-valmsg';
        var ids = (field.getAttribute('aria-describedby') || '').split(/\s+/).filter(Boolean);
        if (ids.indexOf(message.id) < 0) {
            ids.push(message.id);
            field.setAttribute('aria-describedby', ids.join(' '));
        }
        if (field.classList.contains('input-validation-error')) field.setAttribute('aria-invalid', 'true');
    });
})();

// Favourite hearts (Events): toggle the favourite in place — or remove the row
// on My Schedule — via the JSON favourites API, so the action never reloads the
// page and the user's filters/scroll survive. The JS contract (including its
// antiforgery token) is rendered by Views/Shared/_FavouriteButton.cshtml.
(function () {
    function removeRow(btn, allOccurrences) {
        // A day request may delete a whole-event bookmark and clear every occurrence.
        var day = btn.getAttribute('data-day');
        var toggles = document.querySelectorAll('.js-favourite-toggle[data-remove-row="true"][data-event-id="' + btn.getAttribute('data-event-id') + '"]');
        Array.prototype.forEach.call(toggles, function (t) {
            if (!allOccurrences && day !== null && day !== '' && t.getAttribute('data-day') !== day) return;
            var row = t.closest('.list-group-item');
            if (!row) return;
            var list = row.closest('.list-group');
            row.remove();
            // Drop an emptied day group (its heading + list) so no orphan date header lingers.
            if (list && !list.querySelector('.list-group-item')) {
                var heading = list.previousElementSibling;
                if (heading && heading.tagName === 'H4') heading.remove();
                list.remove();
            }
        });
        // Whole schedule cleared — reload so the canonical empty-state message renders.
        if (!document.querySelector('.js-favourite-toggle[data-remove-row="true"]')) window.location.reload();
    }

    document.addEventListener('click', function (e) {
        var btn = e.target.closest('.js-favourite-toggle');
        if (!btn || btn.disabled) return;

        var confirmMsg = btn.getAttribute('data-favourite-confirm');
        if (confirmMsg && !confirm(confirmMsg)) return;

        var favourited = btn.getAttribute('data-favourited') === 'true';
        var url = '/api/events/favourites/' + encodeURIComponent(btn.getAttribute('data-event-id'));
        var day = btn.getAttribute('data-day');
        if (day !== null && day !== '') url += '?day=' + encodeURIComponent(day);

        var controls = document.querySelectorAll('.js-favourite-toggle[data-event-id="' + btn.getAttribute('data-event-id') + '"]');
        Array.prototype.forEach.call(controls, function (control) { control.disabled = true; });
        Humans.postJson(url, undefined, { method: favourited ? 'DELETE' : 'POST', redirect: 'error' })
            .then(function (r) {
                if (!r.ok) throw new Error(r.status);
                return fetch('/api/events/favourites', { redirect: 'error' });
            })
            .then(function (r) {
                if (!r.ok) throw new Error(r.status);
                return r.json();
            })
            .then(function (favourites) {
                var remaining = favourites.filter(function (item) { return item.id === btn.getAttribute('data-event-id'); });
                var remainingDays = new Set(remaining.map(function (item) { return String(item.dayOffset); }));
                Array.prototype.forEach.call(controls, function (control) {
                    if (control.getAttribute('data-remove-row') === 'true') return;
                    var controlDay = control.getAttribute('data-day');
                    var wholeControl = controlDay === null || controlDay === '';
                    var nowFav = wholeControl ? remaining.length > 0 : remainingDays.has(controlDay);
                    control.setAttribute('data-favourited', nowFav ? 'true' : 'false');
                    control.setAttribute('aria-pressed', nowFav ? 'true' : 'false');
                    control.classList.toggle('btn-danger', nowFav);
                    control.classList.toggle('btn-outline-danger', !nowFav);
                    var label = control.getAttribute(nowFav ? 'data-title-remove' : 'data-title-add');
                    if (label) { control.title = label; control.setAttribute('aria-label', label); }
                });
                if (btn.getAttribute('data-remove-row') === 'true') removeRow(btn, remaining.length === 0);
            })
            .catch(function () { showToast(btn.getAttribute('data-error') || 'Something went wrong.', 'danger'); })
            .finally(function () { Array.prototype.forEach.call(controls, function (control) { control.disabled = false; }); });
    });
})();
