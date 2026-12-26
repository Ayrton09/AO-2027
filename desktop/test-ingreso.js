// Los ingresos reales del menú y del acceso directo, con respuestas locales ficticias y sin Electron.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const actualizacion = require('./actualizacion');
const estadoServidor = require('./estado-servidor');
const fuente = fs.readFileSync(require.resolve('./main.js'), 'utf8');
const funciones = fuente.slice(fuente.indexOf('async function prepararIngreso('), fuente.indexOf('function crearVentana()'));
const menu = fuente.slice(fuente.indexOf("delMenu('entrar',"), fuente.indexOf("delMenu('leer-ajustes',"));
// El editor de mapas entra por la misma puerta: versión y firma antes de cargar la página.
const editor = fuente.slice(fuente.indexOf("delMenu('editar-mapas',"), fuente.indexOf('// GUARDAR UN MAPA DEL EDITOR'));

async function probar(desdeMenu, version, fallaConsulta = false, errorFirma = null, configAjena = false, alEditor = false) {
  let firmas = 0, cargas = 0, entrar;
  const contexto = vm.createContext({
    URL, AbortSignal, actualizacion, estadoServidor, console: { error() {} },
    app: { getVersion: () => '1.0.31' }, ESPERA_DE_LA_CONSULTA_MS: 100,
    sinCaptura: async () => { if (fallaConsulta) throw new Error('sin respuesta'); return { ok: true }; },
    jsonConTope: async () => configAjena ? { ok: true } : ({ versionClienteRequerida: version, version: '1.0.31', wsPort: 7667 }),
    prepararFirma: async () => { firmas++; return errorFirma; },
    abrirMenu() {}, ventana: { loadURL() { cargas++; } },
    normalizar: estadoServidor.normalizar, consultar: async () => ({ enLinea: true }),
    config: { servidores: [] }, guardarConfig() {},
    delMenu: (nombre, handler) => { if (nombre === (alEditor ? 'editar-mapas' : 'entrar')) entrar = handler; }, servidor: null,
  });
  vm.runInContext([funciones, menu, editor].join(String.fromCharCode(10)), contexto);
  if (desdeMenu) {
    assert.match(await entrar(null, 'http://127.0.0.1:7669/juego/'), /sin subcarpetas/);
    assert.equal(firmas + cargas, 0, 'un prefijo se rechaza antes de pedir la firma o cargar la página');
  }
  const error = await (desdeMenu ? entrar(null, 'http://ejemplo.test/') : contexto.cargarServidor('http://ejemplo.test/'));
  const compatible = version === '1.0.31' && !fallaConsulta && !configAjena;
  assert.equal(firmas, compatible ? 1 : 0, 'una versión incompatible se frena antes de verificar la firma');
  assert.equal(cargas, compatible && !errorFirma ? 1 : 0, 'no se carga el juego sin versión y firma aceptadas');
  if (!compatible) assert.equal(typeof error, 'string');
  else assert.equal(error, errorFirma);
}

(async () => {
  for (const desdeMenu of [false, true]) {
    for (const version of ['1.0.31', '1.0.30', '1.0.32', null, '']) await probar(desdeMenu, version);
    await probar(desdeMenu, '1.0.31', true);
    await probar(desdeMenu, '1.0.31', false, 'firma inválida');
    await probar(desdeMenu, '1.0.31', false, null, true);
  }
  for (const version of ['1.0.31', '1.0.30', null]) await probar(true, version, false, null, false, true);
  await probar(true, '1.0.31', false, 'firma inválida', false, true);
  await probar(true, '1.0.31', true, null, false, true);
  console.log('test-ingreso: el editor de mapas también exige versión y firma');
  console.log('test-ingreso: menú y acceso directo exigen versión y firma antes de cargar');
})().catch(e => { console.error(e); process.exitCode = 1; });
