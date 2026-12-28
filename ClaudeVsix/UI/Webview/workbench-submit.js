// Keep a local document submission across a short configuration refresh.
// The original composer still owns validation, permission prompts and queueing.
(function () {
    'use strict';

    function keepEditorFocus(event) {
        if (event.button === 0 && event.currentTarget.closest('.rounded-3xl')?.querySelector('[data-composer-attachments-row]')) {
            event.preventDefault();
        }
    }

    function useDocumentSubmit(React, submit, reason, editor, draft, showWaiting) {
        const pending = React.useRef(null);
        const sending = React.useRef(false);

        React.useLayoutEffect(() => {
            const cancel = () => { pending.current = null; };
            const onKey = event => { if (event.key === 'Escape') cancel(); };
            document.addEventListener('visibilitychange', cancel);
            document.addEventListener('keydown', onKey, true);
            return () => {
                cancel();
                document.removeEventListener('visibilitychange', cancel);
                document.removeEventListener('keydown', onKey, true);
            };
        }, []);

        async function send(options) {
            if (sending.current) return;
            sending.current = true;
            try { await submit(options); }
            finally { sending.current = false; }
        }

        React.useLayoutEffect(() => {
            const request = pending.current;
            if (!request) return;
            // ProseMirror documents and the composer's attachment arrays are immutable.
            if (!draft || request.doc !== editor.view.state.doc || request.editor !== editor ||
                !request.draft.every((value, i) => value === draft[i]) ||
                performance.now() >= request.expires || document.hidden) {
                pending.current = null;
                return;
            }
            if (reason === 'loading-local-config') return;
            pending.current = null;
            if (reason == null) void send(request.options);
        });

        return options => {
            pending.current = null;
            if (!draft || options?.promptRawOverride != null) return submit(options);
            if (reason !== 'loading-local-config') return send(options);
            // Keep only the submit intent, never a mouse event or a stale submit callback.
            pending.current = {
                doc: editor.view.state.doc, editor, draft, expires: performance.now() + 5000,
                options: { focusComposerAfterSubmit: options?.focusComposerAfterSubmit }
            };
            showWaiting(reason);
        };
    }

    window.workbenchSubmit = { keepEditorFocus, useDocumentSubmit };
})();
