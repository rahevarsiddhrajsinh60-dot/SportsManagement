/* SPORTIFY — shared behaviour: theme, nav, reveal, count-up, spotlight, quick filter, notifications */
(function () {
    'use strict';
    var root = document.documentElement;
    var $ = function (s, c) { return (c || document).querySelector(s); };
    var $$ = function (s, c) { return Array.prototype.slice.call((c || document).querySelectorAll(s)); };

    /* ---- look (light only): "pink" <-> "volt" ---- */
    var LOOK_KEY = 'sportify_look';
    function currentLook() { return root.getAttribute('data-look') === 'volt' ? 'volt' : 'pink'; }
    function paintLookUi(look) {
        var next = look === 'volt' ? 'Pink' : 'Volt';
        $$('.sf-theme').forEach(function (b) { b.setAttribute('title', 'Switch to the ' + next + ' look'); b.setAttribute('aria-label', 'Switch to the ' + next + ' look'); });
        $$('input[name="lookPick"]').forEach(function (r) { r.checked = r.value === look; });
        var m = $('meta[name="theme-color"]'); if (m) m.setAttribute('content', look === 'volt' ? '#f1efe8' : '#fff3ee');
        var f = document.getElementById('spFavicon'); if (f) f.setAttribute('href', f.getAttribute('data-' + look) || f.getAttribute('href'));
    }
    function setLook(look, persist) {
        look = look === 'volt' ? 'volt' : 'pink';
        var link = document.getElementById('spLook');
        var done = function () { root.setAttribute('data-look', look); paintLookUi(look); };
        if (link && window.__sfCssBase) {
            var nl = document.createElement('link');
            nl.rel = 'stylesheet';
            nl.href = window.__sfCssBase + 'sportify-' + look + '.css?v=' + (window.__sfCssVer || '1');
            nl.onload = function () { done(); if (link.parentNode) link.parentNode.removeChild(link); nl.id = 'spLook'; };
            nl.onerror = function () { nl.remove(); };
            link.parentNode.insertBefore(nl, link.nextSibling);
        } else { done(); }
        if (persist !== false) { try { localStorage.setItem(LOOK_KEY, look); } catch (e) { } }
    }
    window.toggleLook = function () { setLook(currentLook() === 'volt' ? 'pink' : 'volt'); };
    window.toggleTheme = window.toggleLook;           // old name still works
    window.setLook = function (l) { setLook(l); };
    window.addEventListener('storage', function (e) { if (e.key === LOOK_KEY && e.newValue) setLook(e.newValue, false); });
    document.addEventListener('DOMContentLoaded', function () { paintLookUi(currentLook()); });

    /* ---- mobile nav ---- */
    window.toggleNav = function (force) {
        document.body.classList.toggle('sf-nav-open', typeof force === 'boolean' ? force : undefined);
    };

    /* ---- notification peek ---- */
    window.toggleBell = function (e) {
        if (e) e.stopPropagation();
        var p = $('#sfPeek'); if (p) p.classList.toggle('open');
    };
    document.addEventListener('click', function (e) {
        var p = $('#sfPeek');
        if (p && !e.target.closest('.sf-bellwrap')) p.classList.remove('open');
    });
    document.addEventListener('keydown', function (e) {
        if (e.key === 'Escape') { var p = $('#sfPeek'); if (p) p.classList.remove('open'); toggleNav(false); }
    });

    /* ---- dashboard tabs (kept compatible with the old openSection) ---- */
    window.openSection = function (key) {
        $$('.section-view').forEach(function (s) { s.classList.remove('active'); });
        var sec = document.getElementById('sec-' + key);
        if (sec) sec.classList.add('active');
        $$('.sf-tab').forEach(function (t) { t.classList.toggle('active', t.id === 'nav-' + key); });
        var t = document.getElementById('nav-' + key);
        var title = $('#sfTitle');
        if (t && title) title.textContent = t.getAttribute('data-title') || t.textContent.trim();
        runCountUp(sec || document);
    };

    /* ---- count-up for big numbers ---- */
    function runCountUp(scope) {
        $$('.val-lg, .adm-stat-val', scope).forEach(function (el) {
            if (el.dataset.counted || !el.offsetParent) return;
            var m = el.textContent.match(/(\d[\d,]*\.?\d*)/);
            if (!m) return;
            el.dataset.counted = '1';
            var raw = m[1], target = parseFloat(raw.replace(/,/g, ''));
            if (!isFinite(target) || target === 0 || target > 1e7) return;
            var dec = (raw.split('.')[1] || '').length, pre = el.textContent.slice(0, m.index), post = el.textContent.slice(m.index + raw.length);
            var start = null, dur = 1100;
            (function step(ts) {
                if (!start) start = ts;
                var p = Math.min(1, (ts - start) / dur), v = target * (1 - Math.pow(1 - p, 3));
                el.textContent = pre + (dec ? v.toFixed(dec) : Math.round(v).toLocaleString('en-IN')) + post;
                if (p < 1) requestAnimationFrame(step); else el.textContent = pre + raw + post;
            })(performance.now());
        });
    }

    /* ---- quick filter in the top bar ---- */
    function setupFilter() {
        var input = $('#sfFilter'); if (!input) return;
        var holder = input.closest('.sf-filter');
        var has = $$('.sf-content table tbody tr, .sf-content [data-search]').length;
        if (!has) { holder.style.display = 'none'; return; }
        input.addEventListener('input', function () {
            var q = input.value.trim().toLowerCase();
            $$('.sf-content table tbody tr, .sf-content [data-search]').forEach(function (el) {
                var hit = !q || el.textContent.toLowerCase().indexOf(q) > -1;
                var target = el.matches('[data-search]') ? (el.closest('[class*="col-"]') || el) : el;
                target.style.display = hit ? '' : 'none';
            });
        });
    }

    /* ---- pointer spotlight on cards ---- */
    document.addEventListener('pointermove', function (e) {
        var c = e.target.closest && e.target.closest('.ui-card,.adm-card,.stat-box,.tourney-card,.feature-card,.card.h-100');
        if (!c) return;
        var r = c.getBoundingClientRect();
        c.style.setProperty('--mx', (e.clientX - r.left) + 'px');
        c.style.setProperty('--my', (e.clientY - r.top) + 'px');
    }, { passive: true });

    /* ---- one orchestrated entrance (page load only) ---- */
    function entrance() {
        var items = $$('.sf-rise');
        if (!items.length) {
            items = $$('.sf-content > *:not(script):not(style)');
            items.forEach(function (el) { el.classList.add('sf-rise'); });
        }
        items.slice(0, 10).forEach(function (el, i) { el.style.setProperty('--d', (i * 0.035) + 's'); });
        requestAnimationFrame(function () { requestAnimationFrame(function () { items.forEach(function (el) { el.classList.add('in'); }); }); });
    }

    /* ---- sidebar scroll lock across navigations ---- */
    function setupSidebarScroll() {
        var side = $('.sf-side');
        if (!side) return;
        var KEY = 'sf_side_scroll';
        try {
            var saved = sessionStorage.getItem(KEY);
            if (saved !== null) side.scrollTop = parseInt(saved, 10) || 0;
            var active = side.querySelector('.sf-link.active');
            if (active) {
                var sr = side.getBoundingClientRect();
                var ar = active.getBoundingClientRect();
                if (ar.top < sr.top + 8 || ar.bottom > sr.bottom - 8) {
                    active.scrollIntoView({ block: 'nearest', behavior: 'auto' });
                }
            }
        } catch (e) { }
        var save = function () { try { sessionStorage.setItem(KEY, String(side.scrollTop)); } catch (e) { } };
        side.addEventListener('scroll', save, { passive: true });
        $$('.sf-link', side).forEach(function (a) { a.addEventListener('click', save); });
    }

    /* ---- tilt on the landing ticket ---- */
    function tilt() {
        var stage = $('.lp-stage'); if (!stage || window.matchMedia('(pointer:coarse)').matches) return;
        var t = $('.lp-ticket');
        stage.addEventListener('pointermove', function (e) {
            var r = stage.getBoundingClientRect(), x = (e.clientX - r.left) / r.width - .5, y = (e.clientY - r.top) / r.height - .5;
            t.style.animation = 'none';
            t.style.transform = 'rotate(' + (-5 + x * 5) + 'deg) rotateY(' + (-8 + x * 18) + 'deg) rotateX(' + (-y * 12) + 'deg)';
        });
        stage.addEventListener('pointerleave', function () { t.style.animation = ''; t.style.transform = ''; });
    }

    /* ---- modals: move to <body> when they open ----
       .sf-main has its own stacking layer (z-index:1), so a modal inside it would sit
       UNDER Bootstrap's backdrop (which lives in <body>) and nothing could be clicked. */
    document.addEventListener('show.bs.modal', function (e) {
        var m = e.target;
        if (m && m.parentNode !== document.body) document.body.appendChild(m);
    });

    document.addEventListener('DOMContentLoaded', function () {
        setupSidebarScroll();
        setupFilter();
        entrance();
        tilt();
        runCountUp(document);
        $$('.sf-link').forEach(function (a) { a.addEventListener('click', function () { toggleNav(false); }); });
    });
})();