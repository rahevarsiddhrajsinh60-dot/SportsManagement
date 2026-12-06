/* =====================================================================
   SPORTIFY UI BEHAVIOUR
   Theme (same localStorage key as before: sportify_theme), mobile drawer,
   scroll-aware topbar, on-page quick filter, reveal-on-scroll, count-up,
   cursor spotlight and dashboard section switching.
   Every feature degrades gracefully: with JS off the pages are fully visible.
   ===================================================================== */
(function () {
    'use strict';

    var KEY = 'sportify_theme';
    var root = document.documentElement;
    var reduce = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

    /* ---------- LOOK (light only: "volt" <-> "rose") ---------- */
    function currentTheme() { return root.getAttribute('data-theme') === 'rose' ? 'rose' : 'volt'; }

    function paintThemeUi(theme) {
        var next = theme === 'rose' ? 'Volt' : 'Rose';
        document.querySelectorAll('.js-theme-name').forEach(function (el) { el.textContent = next; });
        document.querySelectorAll('.theme-toggle').forEach(function (b) {
            b.setAttribute('title', 'Switch to the ' + next + ' look');
            b.setAttribute('aria-label', 'Switch to the ' + next + ' look');
        });
        document.querySelectorAll('input[name="lookPick"]').forEach(function (r) { r.checked = r.value === theme; });
        var m = document.querySelector('meta[name="theme-color"]');
        if (m) m.setAttribute('content', theme === 'rose' ? '#fff5f1' : '#f1efe8');
        var f = document.getElementById('spFavicon');
        if (f) {
            if (!f.getAttribute('data-volt')) f.setAttribute('data-volt', f.getAttribute('href'));
            f.setAttribute('href', theme === 'rose' ? f.getAttribute('data-rose') : f.getAttribute('data-volt'));
        }
    }

    function setTheme(theme, persist) {
        theme = theme === 'rose' ? 'rose' : 'volt';
        root.setAttribute('data-theme', theme);
        root.setAttribute('data-bs-theme', 'light');
        if (persist !== false) { try { localStorage.setItem(KEY, theme); } catch (e) { } }
        paintThemeUi(theme);
    }

    window.toggleTheme = function () { setTheme(currentTheme() === 'rose' ? 'volt' : 'rose'); };
    window.setLook = function (t) { setTheme(t); };
    window.addEventListener('storage', function (e) { if (e.key === KEY && e.newValue) setTheme(e.newValue, false); });

    /* ---------- MOBILE NAV + NOTIFICATION PEEK ---------- */
    window.toggleNav = function (force) {
        var open = typeof force === 'boolean' ? force : !document.body.classList.contains('nav-open');
        document.body.classList.toggle('nav-open', open);
    };
    window.toggleBell = function (ev) {
        if (ev) ev.stopPropagation();
        var p = document.getElementById('sfPeek');
        if (p) p.classList.toggle('open');
    };
    document.addEventListener('click', function (e) {
        var p = document.getElementById('sfPeek');
        if (p && p.classList.contains('open') && !e.target.closest('.bell-wrap')) p.classList.remove('open');
    });
    document.addEventListener('keydown', function (e) {
        if (e.key === 'Escape') { var p = document.getElementById('sfPeek'); if (p) p.classList.remove('open'); }
    });

    /* ---------- DASHBOARD SECTIONS (Player + Organizer dashboards) ---------- */
    window.openSection = function (key, title) {
        var target = document.getElementById('sec-' + key);
        if (!target) return;
        document.querySelectorAll('.section-view').forEach(function (s) { s.classList.remove('active'); });
        target.classList.add('active');
        document.querySelectorAll('.side-link[data-section]').forEach(function (l) { l.classList.remove('active'); });
        var nav = document.getElementById('nav-' + key);
        if (nav) nav.classList.add('active');
        var bc = document.getElementById('bc-title');
        if (bc && title) bc.textContent = title;
        try { history.replaceState(null, '', '#' + key); } catch (e) { }
        document.body.classList.remove('nav-open');
        window.scrollTo({ top: 0, behavior: reduce ? 'auto' : 'smooth' });
        countUps(target);
    };

    /* ---------- COUNT-UP (only plain integers flagged data-countup) ---------- */
    function countUps(scope) {
        if (reduce) return;
        (scope || document).querySelectorAll('[data-countup]').forEach(function (el) {
            if (el.offsetParent === null) return;           // hidden section: run when shown
            var end = parseInt(el.getAttribute('data-countup'), 10);
            if (isNaN(end) || end <= 0 || el.__done) return;
            el.__done = true;
            var t0 = null, dur = 900 + Math.min(end, 400);
            function step(ts) {
                if (!t0) t0 = ts;
                var p = Math.min((ts - t0) / dur, 1), eased = 1 - Math.pow(1 - p, 3);
                el.textContent = Math.round(end * eased).toLocaleString('en-IN');
                if (p < 1) requestAnimationFrame(step); else el.textContent = el.getAttribute('data-final') || String(end);
            }
            requestAnimationFrame(step);
        });
    }

    document.addEventListener('DOMContentLoaded', function () {
        root.classList.add('js');
        setTheme(currentTheme(), false);   // sync icons + legacy class with the pre-paint theme

        /* mobile drawer */
                document.addEventListener('keydown', function (e) { if (e.key === 'Escape') document.body.classList.remove('nav-open'); });
        document.querySelectorAll('.sidebar a.side-link').forEach(function (a) {
            a.addEventListener('click', function () { document.body.classList.remove('nav-open'); });
        });

        /* scroll-aware topbar */
        var tb = document.querySelector('.topbar');
        if (tb) {
            var onScroll = function () { tb.classList.toggle('scrolled', window.scrollY > 6); };
            window.addEventListener('scroll', onScroll, { passive: true }); onScroll();
        }

        /* quick filter: filters table rows / [data-search] items on the current page */
        var q = document.getElementById('pageSearch') || document.getElementById('sfFilter');
        if (q) {
            q.addEventListener('input', function () {
                var term = q.value.trim().toLowerCase();
                var scope = document.querySelector('.section-view.active') || document.querySelector('.content') || document;
                scope.querySelectorAll('tbody tr, [data-search]').forEach(function (row) {
                    if (row.querySelector('[colspan]') && !row.hasAttribute('data-search')) return; // keep note/empty rows
                    var hit = !term || row.textContent.toLowerCase().indexOf(term) !== -1;
                    row.classList.toggle('sp-hidden', !hit);
                });
            });
            document.addEventListener('keydown', function (e) {
                var tag = (e.target.tagName || '').toLowerCase();
                if ((e.key === '/' && tag !== 'input' && tag !== 'textarea' && tag !== 'select') || ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k')) {
                    e.preventDefault(); q.focus(); q.select();
                }
            });
        }


        /* player search (Player role): live results from /Player/Search */
        var pin = document.getElementById('pageSearch'), pbox = document.getElementById('sfPlayerBox');
        if (pin && pbox && pin.getAttribute('data-players') === '1') {
            var ptimer = null, pseq = 0, pactive = -1;
            var esc = function (t) { var x = document.createElement('div'); x.textContent = t == null ? '' : t; return x.innerHTML; };
            var prows = function () { return Array.prototype.slice.call(pbox.querySelectorAll('a[data-pl]')); };
            var pclose = function () { pbox.classList.remove('open'); pactive = -1; };
            var pmark = function (i) { prows().forEach(function (r, n) { r.classList.toggle('on', n === i); }); pactive = i; };
            var prender = function (list, q) {
                if (!list.length) pbox.innerHTML = '<div class="ps-empty">No players match &ldquo;' + esc(q) + '&rdquo;.</div>';
                else pbox.innerHTML = '<div class="ps-head">Players</div>' + list.map(function (p) {
                    var sub = [p.sport, p.team].filter(Boolean).join(' \u2022 ') || 'Player';
                    return '<a data-pl="1" class="ps-row" href="/Player/ViewProfile/' + p.id + '"><span class="ps-av">' + esc((p.name || '?').charAt(0).toUpperCase()) +
                        '</span><span class="ps-tx"><b>' + esc(p.name) + (p.isMe ? ' (You)' : '') + '</b><small>' + esc(sub) + '</small></span></a>';
                }).join('');
                pactive = -1; pbox.classList.add('open');
            };
            var prun = function () {
                var q = pin.value.trim();
                if (!q) { pclose(); return; }
                var my = ++pseq;
                fetch('/Player/Search?q=' + encodeURIComponent(q), { credentials: 'same-origin', headers: { 'Accept': 'application/json' } })
                    .then(function (r) { return r.ok ? r.json() : []; })
                    .then(function (list) { if (my === pseq) prender(list || [], q); })
                    .catch(function () { });
            };
            pin.addEventListener('input', function () { clearTimeout(ptimer); ptimer = setTimeout(prun, 200); });
            pin.addEventListener('focus', function () { if (pin.value.trim() && pbox.innerHTML) pbox.classList.add('open'); });
            pin.addEventListener('keydown', function (e) {
                var r = prows();
                if (e.key === 'ArrowDown' && r.length) { e.preventDefault(); pmark((pactive + 1) % r.length); }
                else if (e.key === 'ArrowUp' && r.length) { e.preventDefault(); pmark((pactive - 1 + r.length) % r.length); }
                else if (e.key === 'Enter' && r.length) { e.preventDefault(); window.location.href = r[pactive >= 0 ? pactive : 0].getAttribute('href'); }
                else if (e.key === 'Escape') { pclose(); }
            });
            document.addEventListener('click', function (e) { if (!e.target.closest('.search')) pclose(); });
        }

        /* reveal on scroll */
        var items = document.querySelectorAll('.reveal');
        if ('IntersectionObserver' in window && !reduce) {
            var io = new IntersectionObserver(function (entries) {
                entries.forEach(function (en) { if (en.isIntersecting) { en.target.classList.add('in'); io.unobserve(en.target); } });
            }, { threshold: .12, rootMargin: '0px 0px -40px 0px' });
            items.forEach(function (el, i) { el.style.setProperty('--i', i % 6); io.observe(el); });
        } else { items.forEach(function (el) { el.classList.add('in'); }); }

        /* cursor spotlight */
        var raf = 0;
        document.addEventListener('pointermove', function (e) {
            var el = e.target.closest && e.target.closest('.spot, .card');
            if (!el || raf) return;
            raf = requestAnimationFrame(function () {
                var r = el.getBoundingClientRect();
                el.style.setProperty('--mx', (e.clientX - r.left) + 'px');
                el.style.setProperty('--my', (e.clientY - r.top) + 'px');
                raf = 0;
            });
        }, { passive: true });

        /* dashboards: deep link #section, keep data-final text */
        var hash = (location.hash || '').replace('#', '');
        if (hash && document.getElementById('sec-' + hash) && document.getElementById('nav-' + hash)) {
            var navEl = document.getElementById('nav-' + hash);
            window.openSection(hash, (navEl.textContent || '').trim());
        }
        document.querySelectorAll('[data-countup]').forEach(function (el) { el.setAttribute('data-final', el.textContent.trim()); });
        countUps(document);

        /* bell pop when unread badge exists */
        var cnt = document.querySelector('.bell-count');
        if (cnt && !reduce) cnt.classList.add('pop');
    });
})();
