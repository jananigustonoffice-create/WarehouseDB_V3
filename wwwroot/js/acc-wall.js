/* Accessories Wall Display: renders scenes from window.WALL, rotates them,
   and quietly re-fetches /AccessoriesWall/Data so the screen never needs a manual reload. */
(function () {
    'use strict';
    var data = window.WALL || {};
    var params = new URLSearchParams(location.search);
    var intervalSec = clamp(parseInt(params.get('interval'), 10) || 20, 8, 120);
    var refreshSec = clamp(parseInt(params.get('refresh'), 10) || 120, 30, 900);
    var STALE_MIN = 10;

    var idx = Math.max(0, parseInt(params.get('slide'), 10) || 0), paused = false, timer = null, slides = [], lastOk = data.unavailable && data.unavailable.indexOf('Database') > -1 ? null : Date.now();
    var signedOut = false;

    function clamp(n, a, b) { return Math.max(a, Math.min(b, n)); }
    function esc(s) { return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
    function num(n) {
        n = Number(n) || 0;
        var a = Math.abs(n);
        if (a >= 1e6) return (n / 1e6).toFixed(1).replace(/\.0$/, '') + 'M';
        if (a >= 1e4) return (n / 1e3).toFixed(1).replace(/\.0$/, '') + 'K';
        return Math.round(n).toLocaleString();
    }
    var TXT = { good: 'ON TRACK', warn: 'WATCH', bad: 'ACTION NEEDED' };
    var ICO = { good: 'fa-circle-check', warn: 'fa-triangle-exclamation', bad: 'fa-circle-exclamation', info: 'fa-circle-info' };
    function pill(status, extra) { return '<span class="pill s-' + status + (extra || '') + '"><i class="fas ' + ICO[status] + '"></i>' + TXT[status] + '</span>'; }
    function first(l) { return l && l.length ? l[0].text : 'Waiting for data'; }
    function toneOf(n, badAt, warnAt) { return n >= badAt ? 'bad' : n >= warnAt ? 'warn' : 'good'; }

    // ── pieces ───────────────────────────────────────────────
    function gauge(score, label, status) {
        var len = Math.PI * 80, col = status === 'good' ? '#22c55e' : status === 'warn' ? '#fbbf24' : '#ff4d4d', p = 'M20 100 A80 80 0 0 1 180 100';
        return '<svg viewBox="0 0 200 128"><path d="' + p + '" fill="none" stroke="rgba(255,255,255,.14)" stroke-width="18" stroke-linecap="round"/>' +
            '<path d="' + p + '" fill="none" stroke="' + col + '" stroke-width="18" stroke-linecap="round" stroke-dasharray="' + len + '" stroke-dashoffset="' + (len * (1 - score / 100)) + '"/>' +
            '<text x="100" y="90" text-anchor="middle" font-size="52" font-weight="900" fill="#fff">' + score + '</text>' +
            '<text x="100" y="118" text-anchor="middle" font-size="15" font-weight="800" fill="' + col + '">' + esc(label.toUpperCase()) + '</text></svg>';
    }
    function stat(k, v, sub, tone) {
        return '<div class="stat s-' + (tone || 'info') + '" style="--c:var(--' + (tone === 'info' || !tone ? 'ai' : tone) + ')"><div class="k">' + k + '</div><div class="v">' + v + '</div><div class="s">' + (sub || '&nbsp;') + '</div></div>';
    }
    function decisions(list) {
        return '<div class="panel do"><h4><i class="fas fa-bolt"></i> Do now</h4>' + list.map(function (d) {
            return '<div class="dec-item s-' + d.tone + '"><i class="fas ' + ICO[d.tone] + '"></i><span>' + esc(d.text) + '</span></div>';
        }).join('') + '</div>';
    }
    function panel(title, icon, body) { return '<div class="panel"><h4><i class="fas ' + icon + '"></i> ' + title + '</h4>' + body + '</div>'; }
    function rows(items, render, emptyText) {
        if (!items || !items.length) return '<div class="empty"><i class="fas fa-circle-check"></i>' + esc(emptyText) + '</div>';
        return '<div class="rows">' + items.map(render).join('') + '</div>';
    }
    function title(icon, name, status, sub) {
        return '<div class="title s-' + status + '"><span class="ic"><i class="fas ' + icon + '"></i></span>' + name + (sub ? '<small>' + sub + '</small>' : '') + pill(status, ' pulse') + '</div>';
    }
    function poName(p) { return esc(p.po) + ' · ' + esc(p.style); }
    function stateTone(s) { return s === 'Ready' ? 'good' : s === 'Partial' ? 'warn' : 'bad'; }
    function poRow(p) {
        var t = stateTone(p.state);
        return '<div class="row s-' + t + '" style="--c:var(--' + t + ')"><div class="t">' + poName(p) + '<small>' + esc(p.colour) + (p.buyer ? ' · ' + esc(p.buyer) : '') + '</small></div>' +
            '<div class="pbar"><i style="width:' + p.readyPercent + '%"></i></div><div class="n">' + p.readyPercent + '%</div></div>';
    }

    // ── scenes ───────────────────────────────────────────────
    function sceneCommand() {
        var s = data.stores, m = data.md, me = data.merch, c = data.cutting;
        function tile(icon, name, st, big, label, dec) {
            return '<div class="tile s-' + st + '"><div class="tile-h"><i class="fas ' + icon + ' ic"></i>' + name + pill(st, ' pulse') + '</div>' +
                '<div class="hero"><b>' + big + '</b><span>' + label + '</span></div><div class="dec">' + esc(dec) + '</div></div>';
        }
        return '<div class="tiles">' +
            tile('fa-warehouse', 'STORES', s.status, num(s.outOfStockCount), 'items out of stock<br>' + num(s.reorder15Count) + ' more under 15 days', first(s.decisions)) +
            tile('fa-user-tie', 'MD ROOM', m.status, m.healthScore, 'stock health score<br>' + m.healthLabel, first(m.decisions)) +
            tile('fa-bag-shopping', 'MERCHANDISING', me.status, me.poReadyPercent + '%', 'of open POs fully covered<br>' + num(me.blockedPoCount) + ' blocked', first(me.decisions)) +
            tile('fa-scissors', 'CUTTING', c.status, num(c.readyCount), 'PO / styles ready to issue<br>' + num(c.blockedCount) + ' blocked', first(c.decisions)) +
            '</div>';
    }
    function sceneStores() {
        var s = data.stores;
        return title('fa-warehouse', 'STORES', s.status, 'Receiving · Issuing · Stock') +
            '<div class="stats">' +
            stat('Received today', num(s.receivedToday), s.receiptsToday + ' receipt' + (s.receiptsToday === 1 ? '' : 's') + ' · ' + num(s.received7Days) + ' in 7 days', 'info') +
            stat('Issued today', num(s.issuedTodayQty), s.issueVouchersToday + ' issue note' + (s.issueVouchersToday === 1 ? '' : 's'), 'info') +
            stat('Out of stock', num(s.outOfStockCount), num(s.reorder15Count) + ' more under 15 days', toneOf(s.outOfStockCount, 3, 1)) +
            stat('Put-away pending', num(s.putAwayPending), num(s.holdRejectLots) + ' lots on Hold / Reject', toneOf(s.putAwayPending, 50, 1)) +
            '</div><div class="body">' +
            panel('Out of stock — buy first', 'fa-ban', rows(s.stockOuts, function (i) {
                return '<div class="row s-bad" style="--c:var(--bad)"><div class="t">' + esc(i.name) + '<small>' + esc(i.code) + '</small></div><div class="n">' + i.avgDaily + ' / day</div></div>';
            }, 'No item is out of stock')) + decisions(s.decisions) + '</div>';
    }
    function sceneMd() {
        var m = data.md, ch = m.demandChangePercent;
        return title('fa-user-tie', 'MD ROOM', m.status, 'Decisions for management') +
            '<div class="stats">' +
            '<div class="stat gauge s-' + m.status + '" style="--c:var(--' + m.status + ')">' + gauge(m.healthScore, m.healthLabel, m.status) + '</div>' +
            stat('Short vs requirement', num(m.shortageItems), num(m.shortageQty) + ' units to buy', toneOf(m.shortageItems, 10, 1)) +
            stat('POs fully covered', m.poReadyPercent + '%', num(m.blockedPoCount) + ' blocked', m.poReadyPercent >= 80 ? 'good' : m.poReadyPercent >= 50 ? 'warn' : 'bad') +
            stat('Issuance (30 days)', ch == null ? '—' : (ch >= 0 ? '▲ ' : '▼ ') + Math.abs(Math.round(ch)) + '%', num(m.issued30) + ' vs ' + num(m.issuedPrev30) + ' before', 'info') +
            '</div><div class="body">' +
            panel('Biggest shortages — approve purchase', 'fa-scale-unbalanced', rows(m.topShortages, function (i) {
                return '<div class="row s-warn" style="--c:var(--warn)"><div class="t">' + esc(i.name) + '<small>' + esc(i.code) + (i.supplier ? ' · ' + esc(i.supplier) : '') + '</small></div><div class="n">short ' + num(i.shortQty) + '</div></div>';
            }, 'No shortages against requirement')) + decisions(m.decisions) + '</div>';
    }
    function sceneMerch() {
        var me = data.merch;
        return title('fa-bag-shopping', 'MERCHANDISING', me.status, 'PO readiness · Supplier follow-up') +
            '<div class="stats">' +
            stat('Open PO / styles', num(me.openPoCount), 'in material requirement', 'info') +
            stat('Fully covered', num(me.readyPoCount), me.poReadyPercent + '% of open', 'good') +
            stat('Partly covered', num(me.partialPoCount), 'some trims short', me.partialPoCount ? 'warn' : 'good') +
            stat('Blocked', num(me.blockedPoCount), 'zero stock on a required trim', me.blockedPoCount ? 'bad' : 'good') +
            '</div><div class="body c3">' +
            panel('PO / styles needing attention', 'fa-list-check', rows(me.worstPos, poRow, 'Every open PO is fully covered')) +
            panel('Chase these suppliers', 'fa-truck-fast', rows(me.chaseSuppliers, function (s) {
                return '<div class="row s-warn" style="--c:var(--warn)"><div class="t">' + esc(s.supplier) + '<small>' + num(s.shortQty) + ' units short</small></div><div class="n">' + s.shortItems + ' item' + (s.shortItems === 1 ? '' : 's') + '</div></div>';
            }, 'No supplier follow-up needed')) +
            decisions(me.decisions) + '</div>';
    }
    function sceneCutting() {
        var c = data.cutting;
        return title('fa-scissors', 'CUTTING & PRODUCTION', c.status, 'Are trims ready to issue?') +
            '<div class="stats">' +
            stat('Ready to issue', num(c.readyCount), 'all trims in stock', 'good') +
            stat('Can start', num(c.partialCount), 'some trims short', c.partialCount ? 'warn' : 'good') +
            stat('Blocked', num(c.blockedCount), 'waiting for stock', c.blockedCount ? 'bad' : 'good') +
            stat('Issued today', num(c.issuedTodayQty), c.issueVouchersToday + ' note' + (c.issueVouchersToday === 1 ? '' : 's') + (c.interFactoryToday ? ' · ' + c.interFactoryToday + ' inter-factory' : ''), 'info') +
            '</div><div class="body c4">' +
            panel('Blocked — waiting for', 'fa-hand', rows(c.blocked, function (p) {
                return '<div class="row s-bad" style="--c:var(--bad)"><div class="t">' + poName(p) + '<small>' + (esc(p.waiting) || 'zero-stock trim') + '</small></div></div>';
            }, 'Nothing is blocked')) +
            panel('Clear to issue', 'fa-circle-check', rows(c.readyToIssue, function (p) {
                return '<div class="row s-good" style="--c:var(--good)"><div class="t">' + poName(p) + '<small>' + esc(p.colour) + '</small></div><div class="n">' + p.openLines + ' trims</div></div>';
            }, 'No PO is fully covered yet')) +
            panel('Issued to lines today', 'fa-industry', rows(c.linesToday, function (l) {
                return '<div class="row s-info" style="--c:var(--info)"><div class="t">Line ' + esc(l.line) + '<small>' + l.vouchers + ' note' + (l.vouchers === 1 ? '' : 's') + '</small></div><div class="n">' + num(l.qty) + '</div></div>';
            }, 'No issues to lines yet today')) +
            decisions(c.decisions) + '</div>';
    }

    // ── combined (not room-wise) scenes ──────────────────────
    function overallStatus() {
        var all = [data.stores.status, data.md.status, data.merch.status, data.cutting.status];
        return all.indexOf('bad') > -1 ? 'bad' : all.indexOf('warn') > -1 ? 'warn' : 'good';
    }
    // One list for everybody: each team's top decision first, then the most severe of the rest.
    function allDecisions() {
        var order = { bad: 0, warn: 1, info: 2, good: 3 }, groups = [
            ['STORES', data.stores], ['MD / MANAGEMENT', data.md], ['MERCHANDISING', data.merch], ['CUTTING', data.cutting]], pick = [], rest = [];
        groups.forEach(function (g) {
            (g[1].decisions || []).forEach(function (d, i) {
                var item = { tone: d.tone, text: d.text, owner: g[0] };
                (i === 0 ? pick : rest).push(item);
            });
        });
        rest.sort(function (a, b) { return order[a.tone] - order[b.tone]; });
        pick = pick.concat(rest).slice(0, 8);
        pick.sort(function (a, b) { return order[a.tone] - order[b.tone]; });
        return pick;
    }
    function sceneDecisions() {
        var s = data.stores, m = data.md, me = data.merch, c = data.cutting, st = overallStatus();
        var items = allDecisions();
        return title('fa-bolt', 'ALL DECISIONS', st, 'Stores · Merchandising · Cutting · Management') +
            '<div class="stats c5">' +
            '<div class="stat gauge s-' + m.status + '" style="--c:var(--' + m.status + ')">' + gauge(m.healthScore, m.healthLabel, m.status) + '</div>' +
            stat('Out of stock', num(s.outOfStockCount), num(s.reorder15Count) + ' more under 15 days', toneOf(s.outOfStockCount, 3, 1)) +
            stat('Short vs requirement', num(m.shortageItems), num(m.shortageQty) + ' units to buy', toneOf(m.shortageItems, 10, 1)) +
            stat('POs fully covered', m.poReadyPercent + '%', num(me.blockedPoCount) + ' blocked', m.poReadyPercent >= 80 ? 'good' : m.poReadyPercent >= 50 ? 'warn' : 'bad') +
            stat('Issued today', num(c.issuedTodayQty), c.issueVouchersToday + ' note' + (c.issueVouchersToday === 1 ? '' : 's'), 'info') +
            '</div><div class="board">' + (items.length ? items.map(function (d) {
                var cc = d.tone === 'good' ? 'good' : d.tone === 'bad' ? 'bad' : d.tone === 'warn' ? 'warn' : 'info';
                return '<div class="bd s-' + cc + '" style="--c:var(--' + cc + ')"><i class="fas ' + ICO[d.tone] + '"></i><div><span class="own">' + esc(d.owner) + '</span><div class="tx">' + esc(d.text) + '</div></div></div>';
            }).join('') : '<div class="empty">No decisions pending</div>') + '</div>';
    }
    function sceneAct() {
        var s = data.stores, m = data.md, me = data.merch, c = data.cutting;
        return title('fa-crosshairs', 'WHAT TO ACT ON', overallStatus(), 'Items behind the decisions') +
            '<div class="stats">' +
            stat('Received today', num(s.receivedToday), s.receiptsToday + ' receipt' + (s.receiptsToday === 1 ? '' : 's'), 'info') +
            stat('Ready to issue', num(c.readyCount), 'PO / styles fully covered', 'good') +
            stat('Blocked', num(c.blockedCount), 'PO / styles waiting for stock', c.blockedCount ? 'bad' : 'good') +
            stat('Put-away pending', num(s.putAwayPending), num(s.holdRejectLots) + ' lots on Hold / Reject', toneOf(s.putAwayPending, 50, 1)) +
            '</div><div class="body c4">' +
            panel('Out of stock — buy first', 'fa-ban', rows(s.stockOuts, function (i) {
                return '<div class="row s-bad" style="--c:var(--bad)"><div class="t">' + esc(i.name) + '<small>' + esc(i.code) + '</small></div><div class="n">' + i.avgDaily + '/day</div></div>';
            }, 'Nothing out of stock')) +
            panel('Biggest shortages', 'fa-scale-unbalanced', rows(m.topShortages, function (i) {
                return '<div class="row s-warn" style="--c:var(--warn)"><div class="t">' + esc(i.name) + '<small>' + esc(i.code) + (i.supplier ? ' · ' + esc(i.supplier) : '') + '</small></div><div class="n">' + num(i.shortQty) + '</div></div>';
            }, 'No shortages')) +
            panel('Blocked POs — waiting for', 'fa-hand', rows(c.blocked, function (p) {
                return '<div class="row s-bad" style="--c:var(--bad)"><div class="t">' + poName(p) + '<small>' + (esc(p.waiting) || 'zero-stock trim') + '</small></div></div>';
            }, 'No PO is blocked')) +
            panel('Chase suppliers', 'fa-truck-fast', rows(me.chaseSuppliers, function (x) {
                return '<div class="row s-warn" style="--c:var(--warn)"><div class="t">' + esc(x.supplier) + '<small>' + num(x.shortQty) + ' units short</small></div><div class="n">' + x.shortItems + '</div></div>';
            }, 'No follow-up needed')) +
            '</div>';
    }

    // ── simplified scenes (default) ──────────────────────────
    // Rule for every scene: at most 3-4 big numbers and ONE list of max 5 rows,
    // so each screen can be read from across the room in a few seconds.
    var MAXROWS = 5;
    function ex() { return data.extra || {}; }
    function big(k, v, sub, tone) {
        tone = tone || 'info';
        return '<div class="xk s-' + tone + '"><div class="k">' + k + '</div><div class="v">' + v + '</div><div class="s">' + (sub || '&nbsp;') + '</div></div>';
    }
    function kpis(list) { return '<div class="xkpis n' + list.length + '">' + list.join('') + '</div>'; }
    function xlist(head, icon, items, render, emptyText) {
        items = (items || []).slice(0, MAXROWS);
        var body = items.length ? items.map(render).join('') : '<div class="empty"><i class="fas fa-circle-check"></i>' + esc(emptyText) + '</div>';
        return '<div class="xpanel"><h4><i class="fas ' + icon + '"></i> ' + head + '</h4><div class="xrows">' + body + '</div></div>';
    }
    function xrow(tone, name, sub, right) {
        return '<div class="xrow s-' + tone + '"><div class="t">' + name + (sub ? '<small>' + sub + '</small>' : '') + '</div>' + (right ? '<div class="n">' + right + '</div>' : '') + '</div>';
    }

    // 7-day received vs issued: grouped bars, one axis, today's values labelled.
    function trendChart(days) {
        if (!days || !days.length) return '<div class="empty">No movement data</div>';
        var W = 900, H = 300, L = 60, R = 10, T = 30, B = 40, max = 0;
        days.forEach(function (d) { max = Math.max(max, d.received || 0, d.issued || 0); });
        if (!max) max = 1;
        var step = Math.pow(10, Math.floor(Math.log10(max))), top = Math.ceil(max / step) * step;
        var gw = (W - L - R) / days.length, bw = Math.min(46, gw * 0.32), y = function (v) { return T + (H - T - B) * (1 - v / top); };
        var s = '<svg viewBox="0 0 ' + W + ' ' + H + '" class="xchart" role="img" aria-label="Received and issued quantity, last 7 days">';
        [0, 0.5, 1].forEach(function (f) {
            var yy = y(top * f);
            s += '<line x1="' + L + '" x2="' + (W - R) + '" y1="' + yy + '" y2="' + yy + '" stroke="rgba(255,255,255,' + (f ? .08 : .3) + ')"/>' +
                '<text x="' + (L - 10) + '" y="' + (yy + 6) + '" text-anchor="end" font-size="17" fill="#94a3b8">' + num(top * f) + '</text>';
        });
        function bar(x, v, col) {
            var h = Math.max(0, y(0) - y(v)), r = Math.min(4, h);
            if (!h) return '';
            return '<path d="M' + x + ' ' + y(0) + 'V' + (y(v) + r) + 'Q' + x + ' ' + y(v) + ' ' + (x + r) + ' ' + y(v) + 'H' + (x + bw - r) + 'Q' + (x + bw) + ' ' + y(v) + ' ' + (x + bw) + ' ' + (y(v) + r) + 'V' + y(0) + 'Z" fill="' + col + '"/>';
        }
        days.forEach(function (d, i) {
            var cx = L + gw * i + gw / 2, x1 = cx - bw - 1, x2 = cx + 1, last = i === days.length - 1;
            s += bar(x1, d.received || 0, '#38bdf8') + bar(x2, d.issued || 0, '#e2e8f0');
            var dt = new Date(d.date);
            s += '<text x="' + cx + '" y="' + (H - 12) + '" text-anchor="middle" font-size="18" font-weight="' + (last ? 900 : 600) + '" fill="' + (last ? '#fff' : '#94a3b8') + '">' +
                (last ? 'TODAY' : dt.toLocaleDateString(undefined, { weekday: 'short' }).toUpperCase()) + '</text>';
            if (last) {
                s += '<text x="' + (x1 + bw / 2) + '" y="' + (y(d.received || 0) - 8) + '" text-anchor="middle" font-size="18" font-weight="800" fill="#f8fafc">' + num(d.received) + '</text>' +
                    '<text x="' + (x2 + bw / 2) + '" y="' + (y(d.issued || 0) - 8) + '" text-anchor="middle" font-size="18" font-weight="800" fill="#f8fafc">' + num(d.issued) + '</text>';
            }
        });
        return s + '</svg>';
    }

    function xOverview() {
        var s = data.stores, m = data.md, me = data.merch, c = data.cutting, st = overallStatus();
        var items = allDecisions().slice(0, 3);
        return title('fa-gauge-high', 'TODAY AT A GLANCE', st) +
            kpis([
                '<div class="xk gauge s-' + m.status + '">' + gauge(m.healthScore, m.healthLabel, m.status) + '<div class="s">stock health score</div></div>',
                big('Out of stock', num(s.outOfStockCount), num(s.reorder15Count) + ' more run out in 15 days', toneOf(s.outOfStockCount, 3, 1)),
                big('POs fully covered', m.poReadyPercent + '%', num(me.blockedPoCount) + ' blocked', m.poReadyPercent >= 80 ? 'good' : m.poReadyPercent >= 50 ? 'warn' : 'bad'),
                big('Issued today', num(c.issuedTodayQty), c.issueVouchersToday + ' issue note' + (c.issueVouchersToday === 1 ? '' : 's'), 'info')
            ]) +
            '<div class="xpanel do"><h4><i class="fas fa-bolt"></i> Top 3 actions</h4><div class="xrows">' + items.map(function (d) {
                return '<div class="xrow dec s-' + d.tone + '"><i class="fas ' + ICO[d.tone] + '"></i><div class="t"><span class="own">' + esc(d.owner) + '</span>' + esc(d.text) + '</div></div>';
            }).join('') + '</div></div>';
    }
    function xFlow() {
        var s = data.stores, t = ex().trend || [], rec7 = 0, iss7 = 0;
        t.forEach(function (d) { rec7 += d.received || 0; iss7 += d.issued || 0; });
        return title('fa-right-left', 'STOCK MOVEMENT', s.status, 'Received vs issued') +
            kpis([
                big('Received today', num(s.receivedToday), s.receiptsToday + ' receipt' + (s.receiptsToday === 1 ? '' : 's'), 'info'),
                big('Issued today', num(s.issuedTodayQty), s.issueVouchersToday + ' issue note' + (s.issueVouchersToday === 1 ? '' : 's'), 'info'),
                big('Put-away pending', num(s.putAwayPending), num(s.holdRejectLots) + ' lots on Hold / Reject', toneOf(s.putAwayPending, 50, 1))
            ]) +
            '<div class="xpanel"><h4><i class="fas fa-chart-column"></i> Last 7 days' +
            '<span class="legend"><i style="background:#38bdf8"></i>Received ' + num(rec7) + '<i style="background:#e2e8f0"></i>Issued ' + num(iss7) + '</span></h4>' +
            '<div class="xchart-wrap">' + trendChart(t) + '</div></div>';
    }
    function xRisk() {
        var s = data.stores, e = ex(), st = s.outOfStockCount ? s.status : (s.reorder15Count ? 'warn' : 'good');
        var useAged = !(s.stockOuts && s.stockOuts.length);
        return title('fa-triangle-exclamation', 'STOCK RISK', st, 'What to buy · what is sitting') +
            kpis([
                big('Out of stock', num(s.outOfStockCount), 'items still in use', toneOf(s.outOfStockCount, 3, 1)),
                big('Run out ≤ 15 days', num(s.reorder15Count), 'plan reorder now', toneOf(s.reorder15Count, 10, 1)),
                big('Aged ' + (e.agedDays || 90) + '+ days', num(e.agedItems), num(e.agedQty) + ' units in ' + num(e.agedLots) + ' lots', e.agedItems ? 'warn' : 'good')
            ]) +
            (useAged
                ? xlist('Oldest stock — use or transfer', 'fa-hourglass-end', e.topAged, function (i) {
                    return xrow('warn', esc(i.name), esc(i.code) + ' · ' + i.oldestDays + ' days', num(i.qty));
                }, 'No aged stock')
                : xlist('Out of stock — buy first', 'fa-ban', s.stockOuts, function (i) {
                    return xrow('bad', esc(i.name), esc(i.code), i.avgDaily + ' / day');
                }, 'Nothing out of stock'));
    }
    function xShort() {
        var m = data.md, me = data.merch, sup = me.chaseSuppliers || [];
        return title('fa-scale-unbalanced', 'SHORTAGES', m.shortageItems ? (m.shortageItems >= 10 ? 'bad' : 'warn') : 'good', 'Open requirement vs stock') +
            kpis([
                big('Items short', num(m.shortageItems), 'against open requirement', toneOf(m.shortageItems, 10, 1)),
                big('Units to buy', num(m.shortageQty), 'total shortfall', m.shortageQty ? 'warn' : 'good'),
                big('Top supplier to chase', sup.length ? '<span class="txt">' + esc(sup[0].supplier) + '</span>' : '—', sup.length ? sup[0].shortItems + ' items · ' + num(sup[0].shortQty) + ' units' : 'no follow-up needed', sup.length ? 'warn' : 'good')
            ]) +
            xlist('Biggest shortages', 'fa-list-ol', m.topShortages, function (i) {
                return xrow('warn', esc(i.name), esc(i.code) + (i.supplier ? ' · ' + esc(i.supplier) : ''), num(i.shortQty));
            }, 'No shortages against requirement');
    }
    function xBuyers() {
        var me = data.merch;
        return title('fa-users', 'PO READINESS BY BUYER', me.status, num(me.openPoCount) + ' open PO / styles') +
            kpis([
                big('Ready to issue', num(me.readyPoCount), 'all trims in stock', 'good'),
                big('Partly covered', num(me.partialPoCount), 'some trims short', me.partialPoCount ? 'warn' : 'good'),
                big('Blocked', num(me.blockedPoCount), 'a trim has zero stock', me.blockedPoCount ? 'bad' : 'good')
            ]) +
            xlist('Buyers — most blocked first', 'fa-user-tag', ex().buyers, function (b) {
                var tone = b.blocked ? 'bad' : b.partial ? 'warn' : 'good';
                return '<div class="xrow s-' + tone + '"><div class="t">' + esc(b.buyer) + '<small>' + b.open + ' open · ' + b.blocked + ' blocked · ' + b.partial + ' partial</small></div>' +
                    '<div class="pbar"><i style="width:' + b.readyPercent + '%"></i></div><div class="n">' + b.readyPercent + '%</div></div>';
            }, 'No open requirement uploaded');
    }
    function xBlocked() {
        var c = data.cutting;
        return title('fa-hand', 'BLOCKED POs', c.blockedCount ? 'bad' : 'good', 'Cannot issue — waiting for stock') +
            xlist('Waiting for', 'fa-hourglass-half', c.blocked, function (p) {
                return xrow('bad', poName(p), (esc(p.colour) || '') + (p.buyer ? ' · ' + esc(p.buyer) : ''), '<span class="wait">' + (esc(p.waiting) || 'zero-stock trim') + '</span>');
            }, 'Nothing is blocked');
    }

    // Default: simplified rotation. ?view=rooms -> per-department scenes, ?view=classic -> old 2-scene board.
    var view = params.get('view');
    var SCENES = view === 'rooms'
        ? [sceneCommand, sceneStores, sceneMd, sceneMerch, sceneCutting]
        : view === 'classic' ? [sceneDecisions, sceneAct]
        : [xOverview, xFlow, xRisk, xShort, xBuyers, xBlocked];

    // ── render / rotate ──────────────────────────────────────
    function overallPill() {
        var all = [data.stores.status, data.md.status, data.merch.status, data.cutting.status];
        var bad = all.filter(function (s) { return s === 'bad'; }).length, warn = all.filter(function (s) { return s === 'warn'; }).length;
        var st = bad ? 'bad' : warn ? 'warn' : 'good', n = bad + warn;
        return '<span class="pill s-' + st + '"><i class="fas ' + ICO[st] + '"></i>' + (n ? n + (n === 1 ? ' AREA NEEDS' : ' AREAS NEED') + ' ATTENTION' : 'ALL AREAS ON TRACK') + '</span>';
    }
    function render() {
        document.getElementById('stage').innerHTML = SCENES.map(function (fn) {
            try { return '<section class="slide">' + fn() + '</section>'; }
            catch (e) { return '<section class="slide"><div class="empty">Scene unavailable</div></section>'; }
        }).join('');
        slides = [].slice.call(document.querySelectorAll('.slide'));
        document.getElementById('overall').innerHTML = overallPill();
        document.getElementById('dots').innerHTML = SCENES.map(function () { return '<i></i>'; }).join('');
        show(idx, true);
        status();
    }
    function show(i, keepTimer) {
        idx = (i + slides.length) % slides.length;
        slides.forEach(function (s, k) { s.classList.toggle('on', k === idx); });
        [].forEach.call(document.querySelectorAll('#dots i'), function (d, k) { d.classList.toggle('on', k === idx); });
        var bar = document.getElementById('progress');
        bar.style.transition = 'none'; bar.style.width = '0'; void bar.offsetWidth;
        if (!paused) { bar.style.transition = 'width ' + intervalSec + 's linear'; bar.style.width = '100%'; }
        if (!keepTimer || !timer) schedule();
    }
    function schedule() {
        clearTimeout(timer);
        if (paused) return;
        timer = setTimeout(function () { show(idx + 1); }, intervalSec * 1000);
    }

    function status() {
        var b = document.getElementById('banner'), msgs = [], bad = false;
        var ageMin = lastOk ? (Date.now() - lastOk) / 60000 : Infinity;
        if (signedOut) { msgs.push('SIGNED OUT — reload this page and log in again'); bad = true; }
        else if (ageMin > STALE_MIN) { msgs.push('DATA OFFLINE since ' + (lastOk ? new Date(lastOk).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) : 'start') + ' — retrying'); bad = true; }
        if (data.unavailable && data.unavailable.length && data.unavailable.indexOf('Database') < 0)
            msgs.push('Partial data — unavailable: ' + data.unavailable.join(', '));
        b.style.display = msgs.length ? '' : 'none';
        b.className = 'banner' + (bad ? ' bad' : '');
        b.textContent = msgs.join('   |   ');
        document.getElementById('updated').textContent = lastOk ? 'Updated ' + new Date(lastOk).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) + ' · refreshes every ' + Math.round(refreshSec / 60 * 10) / 10 + ' min' : 'Waiting for data…';
    }
    function refresh() {
        fetch('/AccessoriesWall/Data', { credentials: 'same-origin', cache: 'no-store', headers: { 'Accept': 'application/json' } })
            .then(function (r) {
                if (r.redirected || r.status === 401 || r.status === 403) { signedOut = true; throw new Error('auth'); }
                if (!r.ok) throw new Error('http ' + r.status);
                return r.json();
            })
            .then(function (j) { data = j; lastOk = Date.now(); signedOut = false; render(); })
            .catch(function () { status(); });
    }

    function clock() {
        var n = new Date();
        document.getElementById('clkTime').textContent = n.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
        document.getElementById('clkDate').textContent = n.toLocaleDateString(undefined, { weekday: 'long', day: '2-digit', month: 'long', year: 'numeric' });
        status();
    }

    // Pause freezes the current scene (data still refreshes behind it); Resume continues rotating.
    function togglePause() {
        paused = !paused;
        var b = document.getElementById('btnPause');
        if (b) {
            b.className = paused ? 'on' : '';
            b.innerHTML = paused ? '<i class="fas fa-play"></i> <span>Resume</span>' : '<i class="fas fa-pause"></i> <span>Pause</span>';
        }
        document.body.classList.toggle('is-paused', paused);
        show(idx, true);
    }
    function wireControls() {
        var p = document.getElementById('btnPause'), a = document.getElementById('btnPrev'), n = document.getElementById('btnNext');
        if (p) p.addEventListener('click', togglePause);
        if (a) a.addEventListener('click', function () { show(idx - 1); });
        if (n) n.addEventListener('click', function () { show(idx + 1); });
    }

    // Keep the TV awake where the browser allows it.
    function keepAwake() {
        try { if (navigator.wakeLock) navigator.wakeLock.request('screen').catch(function () { }); } catch (e) { }
    }
    document.addEventListener('visibilitychange', function () { if (!document.hidden) keepAwake(); });

    document.addEventListener('keydown', function (e) {
        if (e.key === 'ArrowRight') show(idx + 1);
        else if (e.key === 'ArrowLeft') show(idx - 1);
        else if (e.key === ' ' || e.key === 'Enter' || e.key === 'p' || e.key === 'P') { e.preventDefault(); togglePause(); }
        else if (e.key === 'f' || e.key === 'F') { document.fullscreenElement ? document.exitFullscreen() : document.documentElement.requestFullscreen().catch(function () { }); }
    });
    var hideT;
    document.addEventListener('mousemove', function () {
        document.body.classList.add('show-cursor');
        clearTimeout(hideT);
        hideT = setTimeout(function () { document.body.classList.remove('show-cursor'); }, 3000);
    });

    render(); clock(); keepAwake(); wireControls();
    setInterval(clock, 1000);
    setInterval(refresh, refreshSec * 1000);
    setTimeout(function () { var h = document.getElementById('hint'); if (h) h.style.opacity = 0; }, 15000);
    if (!lastOk) refresh();
})();
