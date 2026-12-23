window.wmsDrawer = (function () {
    const stack = [];
    let nextToken = 1;
    let listenersAttached = false;

    function top() {
        return stack.length > 0 ? stack[stack.length - 1] : null;
    }

    function isVisible(el) {
        return el.getClientRects().length > 0;
    }

    function getFocusable(drawer) {
        const selector = [
            'a[href]',
            'button:not([disabled])',
            'input:not([disabled]):not([type="hidden"])',
            'select:not([disabled])',
            'textarea:not([disabled])',
            '[tabindex]:not([tabindex="-1"])'
        ].join(',');

        return Array.from(drawer.querySelectorAll(selector))
            .filter(el => !el.closest('[inert]') && el.getAttribute('aria-hidden') !== 'true' && isVisible(el));
    }

    function firstField(drawer) {
        const selector = [
            '.drawer-body input:not([disabled]):not([type="hidden"])',
            '.drawer-body select:not([disabled])',
            '.drawer-body textarea:not([disabled])'
        ].join(',');
        return Array.from(drawer.querySelectorAll(selector)).find(isVisible) || null;
    }

    function tryFocusFirst(rec) {
        if (!rec || top() !== rec || rec.focusedFirst)
            return false;

        const field = firstField(rec.drawer);
        if (field) {
            field.focus();
            rec.focusedFirst = true;
            return true;
        }
        return false;
    }

    function addInert(el, rec) {
        if (!el || el.nodeType !== 1)
            return;

        const current = Number(el.getAttribute('data-wms-inert-count') || '0');
        let added = false;
        if (current === 0 && !el.hasAttribute('inert')) {
            el.setAttribute('inert', '');
            el.classList.add('is-inert');
            added = true;
        }
        el.setAttribute('data-wms-inert-count', String(current + 1));
        rec.inerted.push({ el: el, added: added });
    }

    function removeInert(rec) {
        for (const entry of rec.inerted) {
            const el = entry.el;
            const count = Math.max(0, Number(el.getAttribute('data-wms-inert-count') || '1') - 1);
            if (count === 0) {
                el.removeAttribute('data-wms-inert-count');
                if (entry.added) {
                    el.removeAttribute('inert');
                    el.classList.remove('is-inert');
                }
            } else {
                el.setAttribute('data-wms-inert-count', String(count));
            }
        }
        rec.inerted = [];
    }

    function setInertOutside(rec) {
        const drawer = rec.drawer;
        const drawerId = drawer.getAttribute('data-drawer-id');
        let node = drawer;

        while (node && node.parentElement && node !== document.body) {
            const parent = node.parentElement;
            for (const sibling of Array.from(parent.children)) {
                if (sibling === node)
                    continue;
                if (drawerId && sibling.getAttribute('data-drawer-id') === drawerId)
                    continue;
                addInert(sibling, rec);
            }
            node = parent;
        }
    }

    /// Снимает inert, ранее выставленный открытой ниже панелью, с открываемой панели и её подложки.
    function releaseOwnInert(drawer) {
        const targets = [];
        const id = drawer.getAttribute('data-drawer-id');
        if (id) {
            const backdrop = document.querySelector('[data-drawer-backdrop-id="' + id + '"]');
            if (backdrop)
                targets.push(backdrop);
        }
        targets.push(drawer);

        for (const el of targets) {
            for (const rec of stack) {
                const index = rec.inerted.findIndex(entry => entry.el === el);
                if (index < 0)
                    continue;
                const entry = rec.inerted[index];
                rec.inerted.splice(index, 1);
                const count = Math.max(0, Number(el.getAttribute('data-wms-inert-count') || '1') - 1);
                if (count === 0) {
                    el.removeAttribute('data-wms-inert-count');
                    if (entry.added) {
                        el.removeAttribute('inert');
                        el.classList.remove('is-inert');
                    }
                } else {
                    el.setAttribute('data-wms-inert-count', String(count));
                }
            }
        }
    }

    function attachListeners() {
        if (listenersAttached)
            return;
        listenersAttached = true;

        document.addEventListener('keydown', onDocumentKeyDown, true);
        document.addEventListener('focusin', onDocumentFocusIn, true);
    }

    function detachListeners() {
        if (!listenersAttached)
            return;
        listenersAttached = false;
        document.removeEventListener('keydown', onDocumentKeyDown, true);
        document.removeEventListener('focusin', onDocumentFocusIn, true);
    }

    function onDocumentKeyDown(e) {
        const rec = top();
        if (!rec)
            return;

        const drawer = rec.drawer;

        if (e.key === 'Escape') {
            e.preventDefault();
            e.stopPropagation();
            const closeButton = drawer.querySelector('[data-drawer-close]');
            if (closeButton)
                closeButton.click();
            return;
        }

        if (e.key === '/' && !e.ctrlKey && !e.metaKey && !e.altKey) {
            const target = e.target;
            const tag = target && target.tagName ? target.tagName : '';
            if (!/^(INPUT|TEXTAREA|SELECT)$/.test(tag) && !(target && target.isContentEditable)) {
                const search = drawer.querySelector('[data-picker-search]');
                if (search) {
                    e.preventDefault();
                    search.focus();
                }
            }
            return;
        }

        if ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && drawer.querySelector('[data-picker-search]')) {
            const target = e.target;
            if (target instanceof Element &&
                (target.matches('[data-picker-search]') || target.closest('[data-picker-keyboard]'))) {
                e.preventDefault();
                return;
            }
        }

        if (e.key === 'Tab') {
            const items = getFocusable(drawer);
            if (items.length === 0) {
                e.preventDefault();
                drawer.focus();
                return;
            }

            const first = items[0];
            const last = items[items.length - 1];
            const active = document.activeElement;

            if (e.shiftKey) {
                if (active === first || !drawer.contains(active)) {
                    e.preventDefault();
                    last.focus();
                }
            } else if (active === last || !drawer.contains(active)) {
                e.preventDefault();
                first.focus();
            }
        }
    }

    function onDocumentFocusIn(e) {
        const rec = top();
        if (!rec)
            return;
        const target = e.target;
        if (target instanceof Element && rec.drawer.contains(target)) {
            if (/^(INPUT|SELECT|TEXTAREA)$/.test(target.tagName))
                rec.focusedFirst = true;
        }
    }

    function activate(drawer) {
        if (!drawer)
            return;

        const existing = stack.find(r => r.drawer === drawer);
        if (existing) {
            refresh(drawer);
            return;
        }

        const rec = {
            drawer: drawer,
            token: nextToken++,
            lastFocused: document.activeElement instanceof HTMLElement ? document.activeElement : null,
            focusedFirst: false,
            observer: null,
            inerted: []
        };
        stack.push(rec);

        releaseOwnInert(drawer);
        setInertOutside(rec);
        document.body.classList.add('drawer-open');
        attachListeners();

        rec.observer = new MutationObserver(function () {
            if (top() === rec && !rec.focusedFirst)
                tryFocusFirst(rec);
        });
        rec.observer.observe(drawer, { childList: true, subtree: true });

        if (!tryFocusFirst(rec)) {
            const closeButton = drawer.querySelector('[data-drawer-close]');
            if (closeButton)
                closeButton.focus();
        }
    }

    function refresh(drawer) {
        if (!drawer)
            return;
        const rec = stack.find(r => r.drawer === drawer);
        if (rec && top() === rec && !rec.focusedFirst)
            tryFocusFirst(rec);
    }

    function deactivate(drawer) {
        let index;
        if (drawer) {
            index = stack.findIndex(r => r.drawer === drawer);
        } else {
            index = stack.length - 1;
        }

        if (index < 0) {
            if (stack.length === 0) {
                document.body.classList.remove('drawer-open');
                detachListeners();
            }
            return;
        }

        const rec = stack.splice(index, 1)[0];
        if (rec.observer) {
            rec.observer.disconnect();
            rec.observer = null;
        }

        removeInert(rec);

        if (stack.length === 0) {
            document.body.classList.remove('drawer-open');
            detachListeners();
        } else {
            const newTop = top();
            if (newTop && !newTop.focusedFirst)
                tryFocusFirst(newTop);
        }

        if (rec.lastFocused && document.contains(rec.lastFocused)) {
            rec.lastFocused.focus();
        }
    }

    function focusElementId(id) {
        window.setTimeout(function () {
            const el = document.getElementById(id);
            if (el)
                el.focus();
        }, 60);
    }

    function scrollToElement(id) {
        const el = document.getElementById(id);
        if (el && typeof el.scrollIntoView === 'function')
            el.scrollIntoView({ block: 'nearest' });
    }

    return {
        activate: activate,
        refresh: refresh,
        deactivate: deactivate,
        focusElementId: focusElementId,
        scrollToElement: scrollToElement
    };
})();
