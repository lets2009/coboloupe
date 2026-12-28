// @ts-check
'use strict';
const { spawn } = require('child_process');
const fs = require('fs');

/** 裏で動くプログラム（C#）と、1 行 1 件の JSON でやり取りする。 */
class ServerClient {
  /** @param {string} file */
  constructor(file) {
    this.file = file;
    this.nextId = 1;
    /** @type {Map<number, {resolve: (v: any) => void, reject: (e: Error) => void}>} */
    this.waiting = new Map();
    /** @type {import('child_process').ChildProcessWithoutNullStreams | undefined} */
    this.process = undefined;
    this.disposed = false;
    /** @type {(message: string) => void} */
    this.onExit = () => {};
  }

  start() {
    if (this.process) return this.process;
    if (!fs.existsSync(this.file)) throw new Error('この OS 用のプログラムが入っていません。お使いの OS 用の拡張を入れてください。');
    if (process.platform !== 'win32') try { fs.chmodSync(this.file, 0o755); } catch { /* 起動時のエラーで分かる */ }
    const p = spawn(this.file, [], { stdio: 'pipe', windowsHide: true });
    this.process = p;
    let rest = '', errors = '';
    p.stdout.setEncoding('utf8');
    p.stderr.setEncoding('utf8');
    p.stdout.on('data', (chunk) => {
      const lines = (rest + chunk).split('\n');
      rest = lines.pop() ?? '';
      for (const line of lines) this.receive(line);
    });
    p.stderr.on('data', (chunk) => { errors = (errors + chunk).slice(-2000); });
    p.stdin.on('error', () => {}); // 終了後の書き込み。exit 側で知らせる
    const ended = (detail) => {
      if (this.process !== p) return;
      this.process = undefined;
      const message = `裏で動くプログラムが止まりました。「開き直す」を押してください。${detail ? `（${detail}）` : ''}`;
      for (const w of this.waiting.values()) w.reject(new Error(message));
      this.waiting.clear();
      if (!this.disposed) this.onExit(message);
    };
    p.on('error', (e) => ended(e.message));
    p.on('exit', (code) => ended(errors.trim().split('\n')[0] || `終了コード ${code}`));
    return p;
  }

  receive(line) {
    if (!line) return;
    const m = JSON.parse(line);
    const w = this.waiting.get(m.id);
    if (!w) return;
    this.waiting.delete(m.id);
    if (m.error !== undefined) w.reject(new Error(m.error));
    else w.resolve(m.result);
  }

  /** @param {string} method @param {object} [params] @returns {Promise<any>} */
  async request(method, params = {}) {
    if (this.disposed) throw new Error('閉じられています');
    const p = this.start();
    const id = this.nextId++;
    return new Promise((resolve, reject) => {
      this.waiting.set(id, { resolve, reject });
      p.stdin.write(JSON.stringify({ id, method, params }) + '\n');
    });
  }

  dispose() {
    this.disposed = true;
    this.process?.stdin.end();
    this.process?.kill();
  }
}

module.exports = { ServerClient };
