const assert = require('node:assert/strict');
const { comprobarDependencias } = require('./dependencias-armado');
const lock = { packages: {
  'node_modules/electron': { version: '44.11.3' },
  'node_modules/electron-builder': { version: '26.18.0' },
} };
const instaladas = { electron: '44.11.3', 'electron-builder': '26.18.0' };
assert.doesNotThrow(() => comprobarDependencias(lock, n => instaladas[n]));
assert.throws(() => comprobarDependencias(lock, n => n === 'electron' ? '44.10.2' : instaladas[n]), /npm ci/);
assert.throws(() => comprobarDependencias(lock, n => n === 'electron-builder' ? '26.15.3' : instaladas[n]), /npm ci/);
assert.throws(() => comprobarDependencias({ packages: {} }, n => instaladas[n]), /npm ci/);
console.log('test-armado: se bloquea el armado con dependencias distintas de las fijadas');

async function probarTeclas() {
  const { TECLAS_DEF, TECLAS_NOMBRE, leerTeclas, reasignarTecla } = await import('./menu/teclas.mjs');
  assert.deepEqual(Object.keys(TECLAS_DEF), Object.keys(TECLAS_NOMBRE));
  assert.equal(TECLAS_DEF.inventario, 'b');
  assert.match(TECLAS_NOMBRE.inventario, /inventario/);
  const t = leerTeclas(null);
  assert.equal(reasignarTecla(t, 'combate', 'a'), true);
  assert.equal(t.agarrar, '');
  const reinicio = leerTeclas(JSON.stringify(t));
  assert.equal(reinicio.combate, 'a');
  assert.equal(reinicio.agarrar, '');
  assert.equal(leerTeclas('{"combate":"a"}').agarrar, '', 'preferencias anteriores sin el vacío');
  assert.equal(leerTeclas('{"usar":"b"}').inventario, '', 'un atajo nuevo respeta los existentes');
  assert.equal(reasignarTecla(reinicio, 'agarrar', 'shift'), true);
  assert.equal(reasignarTecla(reinicio, 'agarrar', 'escape'), false);
  assert.equal(reinicio.agarrar, 'shift');
  const original = leerTeclas(JSON.stringify(TECLAS_DEF));
  assert.equal(original.agarrar, 'a');
  assert.equal(original.combate, 'c');
  assert.equal(original.inventario, 'b');
  console.log('test-armado: inventario, reasignación, reinicio y restauración de teclas compartidas');
}
probarTeclas().catch(e => { console.error(e); process.exitCode = 1; });
