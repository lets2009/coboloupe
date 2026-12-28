// @ts-check
'use strict';
(() => {
  // @ts-ignore
  const vscode = acquireVsCodeApi();
  const $ = (/** @type {string} */ id) => /** @type {any} */ (document.getElementById(id));
  const grid = $('grid'), spacer = $('spacer'), viewEl = $('view'), head = $('head'), body = $('body');
  const MAX_HEIGHT = 8000000; // ブラウザーが扱える高さに収める。超える分は縮尺で対応する
  const PAD = 16;

  let view = null;            // 列・レイアウト・件数など
  let rows = 0;
  let top = 0;                // いちばん上に見えている行
  let sel = { row: 0, col: 0 };
  let cache = new Map();      // 行番号 → 行の中身
  let generation = 0;         // 開き直したあとに届いた古い返事を捨てる
  let seq = 0;
  const waiting = new Map();
  let charW = 7, lineH = 20, rowH = 22, headH = 46, noW = 60;
  let colX = [0];
  let expectedScroll = 0;

  const request = (method, params) => new Promise((resolve) => {
    waiting.set(++seq, resolve);
    vscode.postMessage({ type: 'request', seq, method, params });
  });

  // ---------- 大きさ ----------

  function measure() {
    const s = document.createElement('span');
    s.style.cssText = 'position:absolute;visibility:hidden;white-space:pre;font-family:var(--mono);font-size:var(--size)';
    s.textContent = '0'.repeat(100);
    document.body.append(s);
    charW = s.getBoundingClientRect().width / 100;
    lineH = Math.round(s.getBoundingClientRect().height * 1.3);
    s.remove();
    document.body.style.setProperty('--line-h', lineH + 'px');
    if (!view) return;
    rowH = (view.mode === 2 ? lineH * 2 : lineH) + 1;
    headH = lineH * 2 + 7;
    noW = Math.ceil(Math.max(4, rows.toLocaleString('en-US').length) * charW) + PAD;
    colX = [0];
    const half = (t) => [...t].reduce((n, c) => n + (c.charCodeAt(0) < 0x100 || (c >= '｡' && c <= 'ﾟ') ? 1 : 2), 0);
    for (const c of view.columns) {
      const chars = Math.max(c.chars, half(c.name), half(c.pic), 6); // 6 は「#不正」が入る幅
      colX.push(colX[colX.length - 1] + Math.ceil(chars * charW) + PAD);
    }
  }

  const visible = () => Math.max(1, Math.floor((grid.clientHeight - headH) / rowH));
  const maxTop = () => Math.max(0, rows - visible());
  const contentHeight = () => Math.min(MAX_HEIGHT, headH + rows * rowH);
  const maxScroll = () => Math.max(0, contentHeight() - grid.clientHeight);
  const scaled = () => headH + rows * rowH > MAX_HEIGHT;

  function resize() {
    if (!view) return;
    spacer.style.height = contentHeight() + 'px';
    spacer.style.width = noW + colX[colX.length - 1] + 'px';
    viewEl.style.width = grid.clientWidth + 'px';
    viewEl.style.height = Math.min(grid.clientHeight, contentHeight()) + 'px';
    setTop(top);
  }

  /** 行を指定して動かす。スクロールバーの位置も合わせる。 */
  function setTop(row) {
    top = Math.min(maxTop(), Math.max(0, Math.round(row)));
    expectedScroll = maxTop() ? (top / maxTop()) * maxScroll() : 0;
    if (Math.abs(grid.scrollTop - expectedScroll) >= 1) grid.scrollTop = expectedScroll;
    draw();
  }

  grid.addEventListener('scroll', () => {
    if (Math.abs(grid.scrollTop - expectedScroll) >= 1.5) { // 自分で動かした分は除く
      expectedScroll = grid.scrollTop;
      top = maxScroll() ? Math.round((grid.scrollTop / maxScroll()) * maxTop()) : 0;
    }
    draw();
  });
  let wheelRest = 0;
  grid.addEventListener('wheel', (e) => {
    if (!scaled() || !e.deltaY || e.shiftKey || e.ctrlKey) return;
    e.preventDefault(); // 縮尺が付くと 1 目盛りで何百行も飛ぶため、行数で動かす
    wheelRest += e.deltaMode ? e.deltaY : e.deltaY / rowH;
    const n = Math.trunc(wheelRest);
    wheelRest -= n;
    if (n) setTop(top + n);
  }, { passive: false });

  // ---------- 描画 ----------

  const el = (cls, text) => {
    const d = document.createElement('div');
    d.className = cls;
    if (text !== undefined) d.textContent = text;
    return d;
  };

  let drawQueued = false;
  function draw() {
    if (drawQueued) return;
    drawQueued = true;
    requestAnimationFrame(() => { drawQueued = false; paint(); });
  }

  function paint() {
    if (!view) return;
    const left = grid.scrollLeft, width = grid.clientWidth;
    let c0 = 0;
    while (c0 < view.columns.length - 1 && colX[c0 + 1] <= left) c0++;
    let c1 = c0;
    while (c1 < view.columns.length && noW + colX[c1] - left < width) c1++;
    const place = (cell, c) => {
      cell.style.left = noW + colX[c] - left + 'px';
      cell.style.width = colX[c + 1] - colX[c] + 'px';
      return cell;
    };
    const number = (text) => { const n = el('cell no', text); n.style.left = '0'; n.style.width = noW + 'px'; return n; };

    const heads = [number('No.')];
    for (let c = c0; c < c1; c++) {
      const col = view.columns[c], h = place(el('cell' + (col.right ? ' right' : '')), c);
      h.append(el('', col.name), el('sub', col.pic));
      h.title = col.tip;
      heads.push(h);
    }
    head.style.height = headH + 'px';
    head.replaceChildren(...heads);

    const count = visible() + 1, lines = [];
    let missing = false;
    for (let r = top; r < Math.min(rows, top + count); r++) {
      const line = el('row' + (r % 2 ? ' odd' : '') + (r === sel.row ? ' current' : ''));
      line.style.top = headH + (r - top) * rowH + 'px';
      line.style.height = rowH + 'px';
      const data = cache.get(r);
      if (!data) missing = true;
      const no = number(data ? data.no : '');
      if (data?.long) { no.classList.add('bad'); no.title = 'レコード長より長い行です（はみ出した分は表示していません）'; }
      line.append(no);
      for (let c = c0; c < c1; c++) {
        const cell = place(el('cell' + (view.columns[c].right ? ' right' : '')), c);
        cell.dataset.row = String(r);
        cell.dataset.col = String(c);
        if (r === sel.row && c === sel.col) cell.classList.add('selected');
        if (data) {
          const [text, hex, bad] = data.cells[c];
          cell.append(el('', text));
          if (hex !== null) { const h = el('sub', hex); h.style.textAlign = 'left'; cell.append(h); }
          if (bad !== null) cell.classList.add('bad');
          cell.title = bad ?? text.trimEnd();
        }
        line.append(cell);
      }
      lines.push(line);
    }
    body.replaceChildren(...lines);
    if (missing) load(count);
  }

  let loading = false;
  async function load(count) {
    if (loading) return; // 今の分が届いてから、そのときに見えている範囲を取りに行く
    loading = true;
    const g = generation, start = Math.max(0, top - count);
    const r = await request('rows', { start, count: Math.min(500, count * 3) });
    loading = false;
    if (g === generation) {
      if (!r) return; // 失敗。エラーは表示済みなので、同じ要求を繰り返さない
      if (cache.size > 3000) cache = new Map();
      r.rows.forEach((row, i) => cache.set(r.start + i, row));
      // 件数が変わったなどで空だったときに、同じ要求を繰り返さない
      if (r.rows.length === 0) return;
    }
    draw();
  }

  // ---------- 選択と 16 進 ----------

  function select(row, col) {
    if (!view || rows === 0) return;
    sel = { row: Math.min(rows - 1, Math.max(0, row)), col: Math.min(view.columns.length - 1, Math.max(0, col)) };
    if (sel.row < top) setTop(sel.row);
    else if (sel.row >= top + visible()) setTop(sel.row - visible() + 1);
    const x0 = colX[sel.col], x1 = colX[sel.col + 1], room = grid.clientWidth - noW;
    if (x0 < grid.scrollLeft || x1 - x0 > room) grid.scrollLeft = x0;
    else if (x1 > grid.scrollLeft + room) grid.scrollLeft = x1 - room;
    draw();
    showHex();
  }

  async function showHex() {
    const g = generation, at = sel;
    const h = await request('hex', { row: at.row, col: at.col });
    if (g !== generation || at !== sel) return;
    $('caption').textContent = h ? h.caption : '';
    const dump = $('dump');
    dump.replaceChildren();
    if (!h) return;
    const n = h.bytes.length / 2, digits = n > 0xffff ? 6 : 4;
    const hit = (i) => i >= h.offset && i < h.offset + h.length;
    let text = '', on = false, firstMark = null;
    const put = (s, m) => {
      if (m !== on && text) flush();
      on = m;
      text += s;
    };
    const flush = () => {
      const node = on ? document.createElement('mark') : document.createElement('span');
      node.textContent = text;
      if (on) firstMark ??= node;
      dump.append(node);
      text = '';
    };
    put(' '.repeat(digits + 2) + [...Array(16).keys()].map((i) => i.toString(16).toUpperCase().padStart(2, '0')).join(' ') + '  文字\n', false);
    for (let o = 0; o < n; o += 16) {
      put(o.toString(16).toUpperCase().padStart(digits, '0') + '  ', false);
      for (let i = o; i < o + 16; i++) {
        if (i < n) { put(h.bytes.substr(i * 2, 2), hit(i)); put(' ', i + 1 < o + 16 && hit(i) && hit(i + 1)); }
        else put('   ', false);
      }
      put(' ', false);
      for (let i = o; i < Math.min(n, o + 16); i++) {
        const b = parseInt(h.bytes.substr(i * 2, 2), 16);
        put(b >= 0x20 && b < 0x7f ? String.fromCharCode(b) : '.', hit(i));
      }
      put('\n', false);
    }
    if (text) flush();
    dump.scrollTop = firstMark ? Math.max(0, firstMark.offsetTop - dump.offsetTop - 40) : 0;
  }

  grid.addEventListener('mousedown', (e) => {
    const cell = e.target.closest?.('[data-row]');
    if (cell) select(Number(cell.dataset.row), Number(cell.dataset.col));
  });
  grid.addEventListener('keydown', (e) => {
    const page = visible() - 1, ctrl = e.ctrlKey || e.metaKey;
    const moves = {
      ArrowUp: [-1, 0], ArrowDown: [1, 0], ArrowLeft: [0, -1], ArrowRight: [0, 1], PageUp: [-page, 0], PageDown: [page, 0],
    };
    if (moves[e.key] && !ctrl && !e.altKey) select(sel.row + moves[e.key][0], sel.col + moves[e.key][1]);
    else if (e.key === 'Home') select(ctrl ? 0 : sel.row, 0);
    else if (e.key === 'End') select(ctrl ? rows - 1 : sel.row, view.columns.length - 1);
    else if (ctrl && e.key.toLowerCase() === 'c' && cache.has(sel.row)) {
      const [text, hex] = cache.get(sel.row).cells[sel.col];
      vscode.postMessage({ type: 'copy', text: hex === null ? text : text + '\t' + hex });
    } else return;
    e.preventDefault();
  });

  // ---------- 上の操作欄 ----------

  const send = (id, event, make) => $(id).addEventListener(event, () => vscode.postMessage(make($(id))));
  send('copybook', 'click', () => ({ type: 'chooseCopybook' }));
  send('choose', 'click', () => ({ type: 'chooseCopybook' }));
  send('reload', 'click', () => ({ type: 'reload' }));
  send('layout', 'change', (s) => ({ type: 'layout', value: s.selectedIndex }));
  send('mode', 'change', (s) => ({ type: 'mode', value: Number(s.value) }));
  const sendFormat = () => {
    const auto = $('format').value === '', n = Math.floor(Number($('length').value));
    if (!auto && !(n >= 1)) return showError('レコード長は 1 以上の数で入れてください');
    vscode.postMessage({ type: 'format', format: auto ? null : Number($('format').value), recordLength: auto ? null : n });
  };
  $('format').addEventListener('change', sendFormat);
  $('length').addEventListener('change', () => {
    if ($('format').value === '') $('format').value = String(view?.format ?? 0); // 長さを決めたら自動判定はやめる
    sendFormat();
  });
  $('goto').addEventListener('keydown', (e) => {
    if (e.key !== 'Enter' || !view) return;
    const n = Number($('goto').value.normalize('NFKC').replaceAll(',', ''));
    if (!Number.isInteger(n) || n < 1) return showError('行番号は 1 以上の数で入れてください');
    showError('');
    setTop(n - 1 - Math.floor(visible() / 2));
    select(n - 1, sel.col);
    grid.focus();
  });
  $('splitter').addEventListener('pointerdown', (e) => {
    const s = $('splitter'), y = e.clientY, h = $('hex').offsetHeight;
    s.setPointerCapture(e.pointerId);
    const move = (m) => { $('hex').style.height = Math.min(innerHeight - 200, Math.max(60, h + y - m.clientY)) + 'px'; };
    s.addEventListener('pointermove', move);
    s.addEventListener('lostpointercapture', () => s.removeEventListener('pointermove', move), { once: true });
  });
  new ResizeObserver(resize).observe(grid);

  function showError(text) {
    $('error').textContent = text ?? '';
    $('error').hidden = !text;
  }

  function showData(on) {
    for (const id of ['grid', 'splitter', 'hex']) $(id).hidden = !on;
    $('empty').hidden = on;
  }

  // ---------- 拡張からの連絡 ----------

  function setStatus(s) {
    rows = s.rows;
    $('status').textContent = s.text + (view.reason ? '　' + view.reason : '');
  }

  /** 行順ファイルは件数を裏で数えるので、終わるまで聞きに行く。 */
  async function poll(g) {
    await new Promise((r) => setTimeout(r, 300));
    if (g !== generation) return;
    const s = await request('status', {});
    if (g !== generation || !s) return;
    setStatus(s);
    measure();
    resize();
    if (!s.final) poll(g);
  }

  addEventListener('message', ({ data: m }) => {
    switch (m.type) {
      case 'reply': waiting.get(m.seq)?.(m.result); waiting.delete(m.seq); break;
      case 'font':
        document.body.style.setProperty('--mono', m.family);
        // 奇数だと半角の幅が 0.5 px 単位になり、丸められて全角 1 字＝半角 2 字がずれる書体がある
        document.body.style.setProperty('--size', Math.max(8, Math.round(m.size / 2) * 2) + 'px');
        measure();
        resize();
        break;
      case 'noCopybook': showData(false); showError(m.text); break;
      case 'error':
        for (const r of waiting.values()) r(null); // 待っている描画を止めない
        waiting.clear();
        showError(m.text);
        if (!view) showData(false);
        break;
      case 'view': {
        const sameColumns = view && JSON.stringify(view.columns.map((c) => c.name)) === JSON.stringify(m.view.columns.map((c) => c.name));
        view = m.view;
        generation++;
        cache = new Map();
        if (!sameColumns) { sel = { row: sel.row, col: 0 }; grid.scrollLeft = 0; }
        showError('');
        showData(true);
        setStatus(view.status);
        sel = { row: Math.max(0, Math.min(sel.row, rows - 1)), col: sel.col };
        $('copybook').textContent = m.copybook;
        $('copybook').title = m.copybookPath + '\n押すと選び直せます';
        $('layout').replaceChildren(...view.layouts.map((n) => new Option(n)));
        $('layout').selectedIndex = view.layout;
        $('mode').value = String(view.mode);
        $('format').value = m.auto ? '' : String(view.format);
        $('length').value = String(view.recordLength);
        measure();
        resize();
        showHex();
        if (!view.status.final) poll(generation);
        break;
      }
    }
  });
  vscode.postMessage({ type: 'ready' });
})();
