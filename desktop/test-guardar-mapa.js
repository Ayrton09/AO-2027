// El guardado del editor de mapas ('guardar-mapa' en main.js), sin Electron: el diálogo y la página que llama son ficticios, el
// disco es una carpeta temporal. Lo que tiene que cumplir:
// - sólo lo atiende la página del editor del server en el que se está (ni el juego, ni otro server, ni sin server);
// - sólo escribe lo que la persona eligió en el diálogo, y si cancela no escribe nada;
// - el archivo queda .json aunque se elija otro nombre, y un texto gigante se rechaza sin abrir el diálogo.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const fuente = fs.readFileSync(require.resolve('./main.js'), 'utf8');
const codigo = fuente.slice(fuente.indexOf('const TOPE_DEL_MAPA'), fuente.indexOf("delMenu('guardar-ajustes',"));

(async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'guardar-mapa-'));
  let dialogos = 0, respuesta = { canceled: false, filePath: path.join(dir, 'mapa-1.json') }, pedido = null;
  let handler;
  const contexto = vm.createContext({
    URL, fs, path, String, servidor: 'http://localhost:7689/', ventana: {},
    app: { getPath: () => dir },
    dialog: { showSaveDialog: async (_v, opciones) => { dialogos++; pedido = opciones; return respuesta; } },
    ipcMain: { handle: (canal, h) => { if (canal === 'guardar-mapa') handler = h; } },
  });
  vm.runInContext(codigo, contexto);
  const desde = (url) => ({ senderFrame: { url } });
  const editor = 'http://localhost:7689/editor-mapas.html';

  // Desde el editor del server actual, guarda lo que se eligió.
  assert.equal(await handler(desde(editor), 'mapa-1-Ullathorpe.json', '{"a":1}'), null);
  assert.equal(fs.readFileSync(path.join(dir, 'mapa-1.json'), 'utf8'), '{"a":1}');
  assert.match(pedido.defaultPath, /mapa-1-Ullathorpe\.json$/);
  // También con ?mapa= en la dirección.
  assert.equal(await handler(desde(editor + '?mapa=5'), 'x', '{}'), null);

  // Nadie más: el juego, otro server, otra página, ni sin server elegido. Y no se llega a abrir el diálogo.
  const antes = dialogos;
  for (const url of ['http://localhost:7689/', 'http://otro:7689/editor-mapas.html', 'http://localhost:7689/estado.html', 'file:///C:/menu.html', ''])
    assert.equal(await handler(desde(url), 'm', '{}'), 'no permitido', url);
  contexto.servidor = null;
  assert.equal(await handler(desde(editor), 'm', '{}'), 'no permitido');
  contexto.servidor = 'http://localhost:7689/';
  assert.equal(dialogos, antes);

  // Un texto gigante o que no es texto, tampoco.
  assert.equal(await handler(desde(editor), 'm', 'x'.repeat(20 * 1024 * 1024 + 1)), 'el mapa es demasiado grande');
  assert.equal(await handler(desde(editor), 'm', { no: 'texto' }), 'el mapa es demasiado grande');

  // Si elige un nombre sin .json, se le agrega. Si cancela, no se escribe nada.
  respuesta = { canceled: false, filePath: path.join(dir, 'sin-extension') };
  assert.equal(await handler(desde(editor), 'm', '{"b":2}'), null);
  assert.ok(fs.existsSync(path.join(dir, 'sin-extension.json')));
  respuesta = { canceled: true, filePath: path.join(dir, 'cancelado.json') };
  assert.equal(await handler(desde(editor), 'm', '{}'), 'cancelado');
  assert.ok(!fs.existsSync(path.join(dir, 'cancelado.json')));

  // El nombre que propone la página no puede salir de la carpeta: se limpia a letras, números, punto, guion.
  respuesta = { canceled: false, filePath: path.join(dir, 'ok.json') };
  await handler(desde(editor), '..\\..\\Windows\\evil<>.json', '{}');
  assert.equal(path.dirname(pedido.defaultPath), dir);
  assert.ok(!/[\\/<>]/.test(path.basename(pedido.defaultPath)));

  fs.rmSync(dir, { recursive: true, force: true });
  console.log('test-guardar-mapa: sólo el editor del server actual guarda, sólo .json, sólo donde se eligió');
})().catch((e) => { console.error(e); process.exit(1); });
