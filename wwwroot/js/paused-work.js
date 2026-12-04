// Pause / Resume for the Issuing and Split screens.
//
//   PausedWork.init({
//     screen:     'split-fabric',              // key, per screen
//     getState:   () => object | null,         // null = nothing on screen to pause
//     titleOf:    state => 'short description', // shown in the Resume list
//     applyState: state => void | Promise,     // put a paused state back on screen
//     clear:      () => void                   // empty the screen after Pause
//   });
//
// Pause saves the screen state on the server (DraftController / ScreenDrafts) for
// the logged-in user and clears the screen; Resume brings it back. Nothing is
// posted to inventory by pausing - the user still submits as normal after resume.
window.PausedWork = (function () {
    function token() {
        var el = document.querySelector('input[name="__RequestVerificationToken"]');
        return el ? el.value : '';
    }
    function esc(s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
        });
    }
    function notify(msg, type, title) {
        if (typeof window.showAlert === 'function') window.showAlert(msg, type, title || '');
        else alert(msg);
    }
    function post(url, data) {
        data.__RequestVerificationToken = token();
        return $.ajax({ url: url, type: 'POST', data: data });
    }

    function init(opt) {
        var $modal, bsModal;

        var $wrap = $('<div class="d-flex align-items-center gap-2 ms-auto"></div>');
        var $pause = $('<button type="button" class="btn btn-warning btn-sm fw-bold"><i class="fas fa-pause me-1"></i>Pause</button>');
        var $resume = $('<button type="button" class="btn btn-light btn-sm fw-bold"><i class="fas fa-play me-1"></i>Resume <span class="badge bg-secondary ms-1 pw-count">0</span></button>');
        $wrap.append($pause, $resume);

        var $header = $('.bg-gradient-primary').first();
        if ($header.length) {
            $header.append($wrap);
        } else {
            $wrap.css({ position: 'fixed', top: '70px', right: '20px', zIndex: 1050 });
            $('body').append($wrap);
        }

        function refreshCount() {
            $.get('/Draft/List', { screen: opt.screen }, function (r) {
                $resume.find('.pw-count').text(r && r.success ? r.data.length : 0);
            });
        }

        function ensureModal() {
            if ($modal) return;
            $modal = $(
                '<div class="modal fade" tabindex="-1" aria-hidden="true"><div class="modal-dialog modal-lg modal-dialog-scrollable"><div class="modal-content">' +
                '<div class="modal-header"><h5 class="modal-title"><i class="fas fa-play me-2"></i>Paused Work</h5>' +
                '<button type="button" class="btn-close" data-bs-dismiss="modal"></button></div>' +
                '<div class="modal-body"><div class="pw-list"></div></div></div></div></div>');
            $('body').append($modal);
            bsModal = new bootstrap.Modal($modal[0]);
        }

        function renderList(rows) {
            var $list = $modal.find('.pw-list').empty();
            if (!rows.length) {
                $list.html('<div class="text-center text-muted py-4">No paused work.</div>');
                return;
            }
            var html = '<table class="table table-hover align-middle mb-0"><thead><tr><th>Paused On</th><th>Details</th><th class="text-end">Action</th></tr></thead><tbody>';
            rows.forEach(function (r) {
                html += '<tr><td class="text-nowrap">' + esc(r.pausedOn) + '</td><td>' + esc(r.title) + '</td>' +
                    '<td class="text-end text-nowrap">' +
                    '<button class="btn btn-sm btn-success me-1 pw-go" data-id="' + r.id + '"><i class="fas fa-play me-1"></i>Resume</button>' +
                    '<button class="btn btn-sm btn-outline-danger pw-del" data-id="' + r.id + '" title="Discard"><i class="fas fa-trash"></i></button>' +
                    '</td></tr>';
            });
            $list.html(html + '</tbody></table>');
        }

        function openList() {
            ensureModal();
            $.get('/Draft/List', { screen: opt.screen }, function (r) {
                var rows = r && r.success ? r.data : [];
                $resume.find('.pw-count').text(rows.length);
                renderList(rows);
                bsModal.show();
            });
        }

        $pause.on('click', function () {
            var state = opt.getState();
            if (!state) {
                notify('There is nothing on the screen to pause.', 'warning', 'Nothing to Pause');
                return;
            }
            $pause.prop('disabled', true);
            post('/Draft/Save', { screen: opt.screen, title: opt.titleOf(state), payload: JSON.stringify(state) })
                .done(function (r) {
                    if (r && r.success) {
                        opt.clear();
                        refreshCount();
                        notify('Work paused. Use Resume to continue it later.', 'success', 'Paused');
                    } else {
                        notify((r && r.message) || 'Could not pause.', 'danger', 'Error');
                    }
                })
                .fail(function (xhr) { notify('Could not pause: ' + (xhr.responseText || xhr.status), 'danger', 'Error'); })
                .always(function () { $pause.prop('disabled', false); });
        });

        $resume.on('click', openList);

        $(document).on('click', '.pw-go', function () {
            if (!$modal || !$modal.has(this).length) return;
            var id = $(this).data('id');
            if (opt.getState() && !confirm('The screen already has work on it. Resuming will replace it. Continue?')) return;
            $.get('/Draft/Get', { id: id }, function (r) {
                if (!r || !r.success) { notify((r && r.message) || 'Paused work not found.', 'danger', 'Error'); return; }
                var state;
                try { state = JSON.parse(r.payload); } catch (e) { notify('Paused work is corrupted.', 'danger', 'Error'); return; }
                bsModal.hide();
                Promise.resolve(opt.applyState(state)).then(function () {
                    // It is back on screen, so it is no longer "paused".
                    post('/Draft/Delete', { id: id }).always(refreshCount);
                    notify('Work resumed.', 'success', 'Resumed');
                }, function (err) {
                    notify('Could not resume: ' + (err && err.message ? err.message : err), 'danger', 'Error');
                });
            });
        });

        $(document).on('click', '.pw-del', function () {
            if (!$modal || !$modal.has(this).length) return;
            if (!confirm('Discard this paused work?')) return;
            var id = $(this).data('id');
            post('/Draft/Delete', { id: id }).done(openList);
        });

        refreshCount();

        // ---- Auto-save: protects against a crash / closed browser / lost session ----
        // The current screen state is saved every few seconds under "<screen>~auto"
        // (one row per user, kept out of the Resume list). On the next visit the user
        // is offered the unsaved work back. It is dropped once the screen is emptied
        // (submitted, paused or cleared) so it never offers stale work.
        var autoKey = opt.screen + '~auto';
        var lastAuto = '';
        var autoReady = false; // false until the "restore?" question has been answered

        function autoSave() {
            if (!autoReady) return;
            var state;
            try { state = opt.getState(); } catch (e) { return; }
            var json = state ? JSON.stringify(state) : '';
            if (json === lastAuto) return;
            lastAuto = json;
            if (state) {
                post('/Draft/Save', { screen: autoKey, title: 'Auto-saved', payload: json, replace: true });
            } else {
                // Delete any auto row for this screen.
                $.get('/Draft/List', { screen: autoKey }, function (r) {
                    if (r && r.success) r.data.forEach(function (d) { post('/Draft/Delete', { id: d.id }); });
                });
            }
        }

        $.get('/Draft/List', { screen: autoKey }, function (r) {
            var row = r && r.success && r.data.length ? r.data[0] : null;
            if (!row) { autoReady = true; return; }
            setTimeout(function () {
                if (opt.getState()) { autoReady = true; return; }
                if (!confirm('Unsaved work from ' + row.pausedOn + ' was found (the screen may have closed or crashed).\n\nRestore it?')) {
                    post('/Draft/Delete', { id: row.id }).always(function () { autoReady = true; });
                    return;
                }
                $.get('/Draft/Get', { id: row.id }, function (g) {
                    var state;
                    try { state = JSON.parse(g.payload); } catch (e) { autoReady = true; return; }
                    Promise.resolve(opt.applyState(state)).then(function () {
                        notify('Unsaved work restored.', 'success', 'Restored');
                    }, function (err) {
                        notify('Could not restore: ' + (err && err.message ? err.message : err), 'danger', 'Error');
                    }).then(function () { autoReady = true; });
                });
            }, 800);
        });

        setInterval(autoSave, 5000);
        document.addEventListener('visibilitychange', function () { if (document.hidden) autoSave(); });
    }

    return { init: init };
})();
