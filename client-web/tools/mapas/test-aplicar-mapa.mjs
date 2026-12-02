// PRUEBA DE aplicar-mapa.mjs, sobre una copia de los archivos del juego (nunca toca los de verdad).
//
// 1. Leer y reescribir cada tabla de la data sin cambios devuelve LOS MISMOS BYTES: si no, aplicar un mapa reescribiría el
//    archivo entero y el diff no se podría revisar.
// 2. Un mapa abierto tal como lo abre el editor (el mapN.json del cliente más lo que sirve api/editor/mapa-N.json) y
//    aplicado sin tocar nada NO CAMBIA NINGÚN ARCHIVO. Eso prueba que las reglas que el aplicador deriva —el agua, las
//    baldosas bajo techo, el gráfico de cada objeto— son las mismas con las que se armaron los mapas del juego.
// 3. Un cambio de verdad (una baldosa bloqueada, una criatura nueva) aparece en las dos puntas: el cliente y el servidor.
// 4. Un mapa nuevo entra con su número, y uno marcado como nuevo no pisa uno existente.
//
// Uso:  node client-web/tools/mapas/test-aplicar-mapa.mjs
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import assert from 'node:assert/strict';
import { RAIZ, aplicar, leerTablaOrdenada, escribirTablaOrdenada, validar } from './aplicar-mapa.mjs';

const TABLAS = ['MapTerrain.json', 'MapExits.json', 'MapTriggers.json', 'MapObjects.json', 'MapSpawns.json', 'MapInfo.json'];
const MAPAS = [1, 2, 15, 152, 200, 300];   // ciudad (con criaturas que el cliente no tiene), el sendero, el desierto del fixture, otros
const CLIENTE_ATRASADO = 1;   // la data le sumó criaturas (los Hechiceros) que el mapN.json del cliente no lista

let fallas = 0;
const prueba = (nombre, fn) => {
  try { fn(); console.log('  OK   ' + nombre); } catch (e) { fallas++; console.log('  FALLO ' + nombre + '\n        ' + e.message.split('\n')[0]); }
};

// Copia de lo que el aplicador toca: la data entera (chica) y los mapN.json que se prueban.
function copia() {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'aplicar-mapa-'));
  fs.cpSync(path.join(RAIZ, 'gamedata'), path.join(dir, 'gamedata'), { recursive: true });
  fs.mkdirSync(path.join(dir, 'client-web', 'assets'), { recursive: true });
  for (const n of MAPAS) fs.copyFileSync(path.join(RAIZ, 'client-web', 'assets', `map${n}.json`), path.join(dir, 'client-web', 'assets', `map${n}.json`));
  return dir;
}

// Lo mismo que arma el editor al abrir un mapa del juego.
function abrirComoElEditor(raiz, n) {
  const c = JSON.parse(fs.readFileSync(path.join(raiz, 'client-web', 'assets', `map${n}.json`), 'utf8'));
  const tabla = (f) => leerTablaOrdenada(path.join(raiz, 'gamedata', f)).mapa.get(String(n));
  const info = tabla('MapInfo.json');
  return {
    formato: 'ao2027-mapa', version: 1, numero: n, nuevo: false,
    xmin: c.xmin, ymin: c.ymin, w: c.w, h: c.h, ground: c.ground,
    objects: c.objects, decorations: c.decorations, roofs: c.roofs,
    blocked: c.blocked, exits: c.exits, npcs: tabla('MapSpawns.json') || [], luces: c.luces, particulas: c.particulas,
    objetos: tabla('MapObjects.json') || [], triggers: tabla('MapTriggers.json') || [],
    info, letterGrh: c.letterGrh,
  };
}

const huella = (dir) => Object.fromEntries([
  ...TABLAS.map((t) => ['gamedata/' + t, fs.readFileSync(path.join(dir, 'gamedata', t), 'utf8')]),
  ...MAPAS.map((n) => [`map${n}`, fs.readFileSync(path.join(dir, 'client-web', 'assets', `map${n}.json`), 'utf8')]),
]);

console.log('aplicar-mapa:');
const dir = copia();
try {
  prueba('cada tabla se reescribe con los mismos bytes', () => {
    for (const t of TABLAS) {
      const ruta = path.join(dir, 'gamedata', t);
      assert.equal(escribirTablaOrdenada(leerTablaOrdenada(ruta)), fs.readFileSync(ruta, 'utf8'), t);
    }
  });

  prueba('abrir y aplicar sin tocar nada no cambia ningún archivo', () => {
    const antes = huella(dir);
    for (const n of MAPAS.filter((x) => x !== CLIENTE_ATRASADO)) {
      const cambiados = aplicar(abrirComoElEditor(dir, n), { raiz: dir });
      assert.deepEqual(cambiados, [], `mapa ${n} cambió ${cambiados.join(', ')}`);
    }
    assert.deepEqual(huella(dir), antes);
  });

  prueba('donde el cliente quedó atrás, aplicar sólo le pone al día las criaturas', () => {
    const cambiados = aplicar(abrirComoElEditor(dir, CLIENTE_ATRASADO), { raiz: dir });
    assert.deepEqual(cambiados, [path.join('client-web', 'assets', `map${CLIENTE_ATRASADO}.json`)]);
    const c = JSON.parse(fs.readFileSync(path.join(dir, 'client-web', 'assets', `map${CLIENTE_ATRASADO}.json`), 'utf8'));
    assert.deepEqual(c.npcs, leerTablaOrdenada(path.join(dir, 'gamedata', 'MapSpawns.json')).mapa.get(String(CLIENTE_ATRASADO)));
  });

  prueba('un bloqueo y una criatura nuevos llegan al cliente y al servidor', () => {
    const m = abrirComoElEditor(dir, 15);
    m.blocked = [...m.blocked, [70, 70]];
    m.npcs = [...m.npcs, [71, 71, 10]];
    const cambiados = aplicar(m, { raiz: dir });
    assert.ok(cambiados.includes(path.join('client-web', 'assets', 'map15.json')));
    assert.ok(cambiados.includes(path.join('gamedata', 'MapTerrain.json')));
    assert.ok(cambiados.includes(path.join('gamedata', 'MapSpawns.json')));
    assert.ok(!cambiados.includes(path.join('gamedata', 'MapExits.json')));
    const spawns = leerTablaOrdenada(path.join(dir, 'gamedata', 'MapSpawns.json')).mapa.get('15');
    assert.deepEqual(spawns.at(-1), [71, 71, 10]);
    // Y el resto de las filas de la tabla queda igual: sólo cambia la del mapa.
    const otra = leerTablaOrdenada(path.join(RAIZ, 'gamedata', 'MapSpawns.json')).mapa.get('1');
    assert.deepEqual(leerTablaOrdenada(path.join(dir, 'gamedata', 'MapSpawns.json')).mapa.get('1'), otra);
  });

  prueba('un mapa nuevo entra, y uno "nuevo" no pisa uno existente', () => {
    const base = abrirComoElEditor(dir, 1);
    const nuevo = { ...base, numero: 9001, nuevo: true, npcs: [], objetos: [], exits: [], triggers: [], info: { ...base.info, name: 'Isla de Prueba' } };
    aplicar(nuevo, { raiz: dir });
    assert.equal(leerTablaOrdenada(path.join(dir, 'gamedata', 'MapInfo.json')).mapa.get('9001').name, 'Isla de Prueba');
    assert.ok(fs.existsSync(path.join(dir, 'client-web', 'assets', 'map9001.json')));
    assert.equal(leerTablaOrdenada(path.join(dir, 'gamedata', 'MapSpawns.json')).mapa.has('9001'), false);
    assert.throws(() => aplicar({ ...nuevo, numero: 1 }, { raiz: dir }), /ya existe/);
  });

  prueba('un archivo roto se rechaza con el motivo', () => {
    assert.ok(validar({ formato: 'otro' }).length > 0);
    const m = abrirComoElEditor(dir, 1);
    assert.match(validar({ ...m, exits: [[5, 5, 0, 1, 1]] }).join(), /salida/);
    assert.match(validar({ ...m, npcs: [[0, 300, 1]] }).join(), /fuera del mapa/);
  });
} finally {
  fs.rmSync(dir, { recursive: true, force: true });
}
if (fallas) { console.log(`aplicar-mapa: ${fallas} prueba(s) fallaron`); process.exit(1); }
console.log('aplicar-mapa: todo bien');
