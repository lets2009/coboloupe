// @ts-check
'use strict';
const vscode = require('vscode');
const path = require('path');
const fs = require('fs');
const crypto = require('crypto');
const { ServerClient } = require('./server-client');

const VIEW_TYPE = 'coboloupe.viewer';
const COPYBOOK_EXTENSIONS = ['cpy', 'cbl', 'cob', 'copy', 'xlsx'];

/** @param {vscode.ExtensionContext} context */
function activate(context) {
  const provider = new ViewerProvider(context);
  context.subscriptions.push(
    vscode.window.registerCustomEditorProvider(VIEW_TYPE, provider, { webviewOptions: { retainContextWhenHidden: true } }),
    vscode.commands.registerCommand('coboloupe.open', async (uri) => {
      const target = uri ?? activeFile() ?? (await pickFile('見たいデータファイルを選ぶ'));
      if (target) await vscode.commands.executeCommand('vscode.openWith', target, VIEW_TYPE);
    }),
    vscode.commands.registerCommand('coboloupe.chooseCopybook', () => provider.active?.chooseCopybook()),
    vscode.workspace.onDidChangeConfiguration((e) => {
      if (e.affectsConfiguration('coboloupe')) for (const v of provider.viewers) v.postFont();
    }),
  );
  return { provider }; // 動作確認用
}

function activeFile() {
  const input = vscode.window.tabGroups.activeTabGroup.activeTab?.input;
  return input instanceof vscode.TabInputText || input instanceof vscode.TabInputCustom ? input.uri : undefined;
}

/** @param {string} title @param {vscode.Uri} [folder] @param {Record<string,string[]>} [filters] */
async function pickFile(title, folder, filters) {
  const r = await vscode.window.showOpenDialog({ title, openLabel: '選ぶ', defaultUri: folder, filters });
  return r?.[0];
}

class ViewerProvider {
  /** @param {vscode.ExtensionContext} context */
  constructor(context) {
    this.context = context;
    /** @type {Set<Viewer>} */
    this.viewers = new Set();
  }

  get active() { return [...this.viewers].find((v) => v.panel.active); }

  openCustomDocument(uri) { return { uri, dispose() {} }; }

  async resolveCustomEditor(document, panel) {
    const viewer = new Viewer(this.context, document.uri, panel);
    this.viewers.add(viewer);
    panel.onDidDispose(() => { this.viewers.delete(viewer); viewer.dispose(); });
    viewer.show();
  }
}

/** 1 つのタブ。裏で動くプログラムを 1 つ持つ。 */
class Viewer {
  /** @param {vscode.ExtensionContext} context @param {vscode.Uri} uri @param {vscode.WebviewPanel} panel */
  constructor(context, uri, panel) {
    this.context = context;
    this.uri = uri;
    this.panel = panel;
    this.disposed = false;
    /** @type {{copybook?: string, format?: number, recordLength?: number, layout?: number, mode?: number}} */
    this.state = context.workspaceState.get(this.key) ?? {};
    this.server = new ServerClient(serverPath(context));
    this.server.onExit = (message) => { if (!this.disposed) this.post({ type: 'error', text: message }); };
  }

  get key() { return 'data:' + this.uri.fsPath; }
  post(message) { if (!this.disposed) this.panel.webview.postMessage(message); }
  save() { return this.context.workspaceState.update(this.key, this.state); }

  show() {
    const webview = this.panel.webview;
    webview.options = { enableScripts: true, localResourceRoots: [vscode.Uri.joinPath(this.context.extensionUri, 'media')] };
    webview.onDidReceiveMessage((m) => this.onMessage(m));
    webview.html = this.html(webview);
  }

  postFont() {
    const c = vscode.workspace.getConfiguration('coboloupe');
    this.post({ type: 'font', family: c.get('fontFamily'), size: c.get('fontSize') });
  }

  async onMessage(m) {
    try {
      switch (m.type) {
        case 'ready':
          this.postFont();
          this.state.copybook ??= sameNameCopybook(this.uri.fsPath);
          if (this.state.copybook) await this.open();
          else { this.post({ type: 'noCopybook' }); await this.chooseCopybook(); }
          break;
        case 'chooseCopybook': await this.chooseCopybook(); break;
        case 'reload': if (this.state.copybook) await this.open(); break;
        case 'format':
          this.state.format = m.format ?? undefined;
          this.state.recordLength = m.recordLength ?? undefined;
          await this.open();
          break;
        case 'layout': case 'mode': {
          const params = m.type === 'layout' ? { index: m.value } : { mode: m.value };
          const view = await this.server.request(m.type, params);
          this.state[m.type] = m.value;
          await this.save();
          this.postView(view);
          break;
        }
        case 'copy': await vscode.env.clipboard.writeText(String(m.text)); break;
        case 'request': // 表の中身・16 進・件数。返事に同じ番号を付けて返す
          if (!['rows', 'hex', 'status'].includes(m.method)) return;
          this.post({ type: 'reply', seq: m.seq, result: await this.server.request(m.method, m.params) });
          break;
      }
    } catch (e) {
      this.post({ type: 'error', text: message(e) });
    }
  }

  async open() {
    const s = this.state;
    let view = await this.server.request('open', { data: this.uri.fsPath, copybook: s.copybook, format: s.format, recordLength: s.recordLength });
    if (s.mode) view = await this.server.request('mode', { mode: s.mode });
    if (s.layout && s.layout < view.layouts.length) view = await this.server.request('layout', { index: s.layout });
    await this.save();
    this.postView(view);
  }

  postView(view) {
    this.post({ type: 'view', view, copybook: path.basename(this.state.copybook ?? ''), copybookPath: this.state.copybook, auto: this.state.format === undefined });
  }

  async chooseCopybook() {
    const dir = path.dirname(this.uri.fsPath);
    const found = new Set(copybooksIn(dir));
    for (const u of await vscode.workspace.findFiles(`**/*.{${COPYBOOK_EXTENSIONS.flatMap((e) => [e, e.toUpperCase()]).join(',')}}`, undefined, 1000))
      if (u.scheme === 'file') found.add(u.fsPath);
    found.delete(this.uri.fsPath);
    const stem = path.parse(this.uri.fsPath).name.toLowerCase();
    const rank = (f) => (path.parse(f).name.toLowerCase() === stem ? 0 : path.dirname(f) === dir ? 1 : 2);
    /** @type {(vscode.QuickPickItem & {file?: string})[]} */
    const items = [...found].sort((a, b) => rank(a) - rank(b) || a.localeCompare(b))
      .map((f) => ({ label: path.basename(f), description: path.dirname(f), file: f }));
    items.push({ label: '$(folder-opened) ほかのファイルを選ぶ…', alwaysShow: true });
    const pick = await vscode.window.showQuickPick(items, { title: `${path.basename(this.uri.fsPath)} のコピー句`, placeHolder: 'このデータの並びを定義したコピー句を選んでください', matchOnDescription: true });
    if (!pick) return;
    const file = pick.file ?? (await pickFile('コピー句を選ぶ', vscode.Uri.file(dir), { 'コピー句・レイアウト': COPYBOOK_EXTENSIONS, 'すべてのファイル': ['*'] }))?.fsPath;
    if (!file || this.disposed) return;
    const before = this.state;
    this.state = { copybook: file, mode: before.mode }; // 形式・レコード長は、新しいコピー句で判定し直す
    try { await this.open(); }
    catch (e) {
      this.state = before;
      this.post({ type: before.copybook ? 'error' : 'noCopybook', text: message(e) });
    }
  }

  dispose() {
    this.disposed = true;
    this.server.dispose();
  }

  /** @param {vscode.Webview} webview */
  html(webview) {
    const nonce = crypto.randomBytes(16).toString('hex');
    const media = (f) => webview.asWebviewUri(vscode.Uri.joinPath(this.context.extensionUri, 'media', f));
    return fs.readFileSync(path.join(this.context.extensionPath, 'media', 'viewer.html'), 'utf8')
      .replaceAll('{{nonce}}', nonce)
      .replaceAll('{{csp}}', webview.cspSource)
      .replaceAll('{{css}}', String(media('viewer.css')))
      .replaceAll('{{js}}', String(media('viewer.js')));
  }
}

const message = (e) => (e instanceof Error ? e.message : String(e));

/** @param {string} dir */
function copybooksIn(dir) {
  try {
    return fs.readdirSync(dir)
      .filter((f) => COPYBOOK_EXTENSIONS.includes(path.extname(f).slice(1).toLowerCase()) && !f.startsWith('~$'))
      .map((f) => path.join(dir, f));
  } catch { return []; }
}

/** データと同じ場所にある同じ名前のコピー句（例：URIAGE.dat と URIAGE.cpy）。 @param {string} data */
function sameNameCopybook(data) {
  const stem = path.parse(data).name.toLowerCase();
  return copybooksIn(path.dirname(data)).find((f) => f !== data && path.extname(f).toLowerCase() !== '.xlsx' && path.parse(f).name.toLowerCase() === stem);
}

/** @param {vscode.ExtensionContext} context */
function serverPath(context) {
  return path.join(context.extensionPath, 'server', process.platform === 'win32' ? 'coboloupe-server.exe' : 'coboloupe-server');
}

module.exports = { activate, deactivate() {} };
