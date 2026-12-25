// Only product chrome is relabelled. Conversation text and editor content stay untouched.
(function () {
    'use strict';
    const logo = new URL('https://__CLAUDE_ASSET_HOST__/ClaudeWorkbench.svg');
    function brand(node) {
        if (node.nodeType === Node.TEXT_NODE) {
            if (!node.parentElement?.closest('button, [role="menuitem"], [role="dialog"], h1, h2, h3, label, nav, [role="tab"], section, [role="tooltip"]')) return;
            if (node.parentElement.closest('[contenteditable], .thread-scroll-container, pre, code')) return;
            if (/\bCodex\b/.test(node.nodeValue)) node.nodeValue = node.nodeValue.replace(/\bCodex\b/g, 'Claude');
            return;
        }
        if (node.nodeType !== Node.ELEMENT_NODE) return;
        if (node.matches('script,style,[contenteditable],.thread-scroll-container,pre,code')) return;
        for (const attribute of ['title', 'aria-label', 'alt']) {
            const value = node.getAttribute(attribute);
            if (value?.includes('Codex')) node.setAttribute(attribute, value.replace(/\bCodex\b/g, 'Claude'));
        }
        if (node.matches('svg') && node.querySelector('path[d^="M330.34 313.62"]')) {
            node.style.background = 'center / contain no-repeat url("' + logo.href + '")';
            node.style.fill = 'transparent';
        }
        for (const child of node.childNodes) brand(child);
    }
    const observer = new MutationObserver(changes => {
        for (const change of changes) {
            if (change.type === 'characterData') brand(change.target);
            for (const node of change.addedNodes) brand(node);
        }
    });
    observer.observe(document.documentElement, { subtree: true, childList: true, characterData: true });
})();
