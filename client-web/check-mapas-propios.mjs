// LOS MAPAS PROPIOS DEL SERVER, del lado del cliente y del editor. Se corren las funciones reales de index.html y de
// editor-mapas.html (sacadas con la API de TypeScript, como check-interacciones.mjs) con lo mínimo alrededor:
// - el cliente pide un mapa propio por api/mapas/ y los demás por assets/;
// - si el primer mapa resulta propio cuando llega la config, el dibujo que queda es el propio aunque el original llegue después;
// - la revisión del editor no avisa lo que el mapa ya traía, sí lo que se agrega (también una segunda criatura en la misma
//   baldosa), y un mapa nuevo o un archivo abierto se revisan enteros.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import ts from 'typescript-api';

function piezas(archivo, patron) {
  const html = readFileSync(new URL(archivo, import.meta.url), 'utf8');
  const script = html.match(patron)[1];
  const ast = ts.createSourceFile(archivo + '.js', script, ts.ScriptTarget.Latest, true, ts.ScriptKind.JS);
  const funcion = (nombre) => {
    const f = ast.statements.find((n) => ts.isFunctionDeclaration(n) && n.name?.text === nombre);
    assert.ok(f, `falta la función ${nombre} en ${archivo}`);
    return f.getText(ast);
  };
  const constante = (nombre) => {
    for (const s of ast.statements.filter(ts.isVariableStatement))
      for (const d of s.declarationList.declarations)
        if (d.name.getText(ast) === nombre) return `var ${nombre} = ${d.initializer.getText(ast)};`;
    throw new Error(`falta la declaración ${nombre} en ${archivo}`);
  };
  return { script, funcion, constante };
}

// ── EL CLIENTE ───────────────────────────────────────────────────────────────────────────────────────────
{
  const c = piezas('./index.html', /<script type="module">([\s\S]*?)<\/script>/);
  const pedidos = [];
  const ctx = vm.createContext({
    mapasPropios: new Set(), map: null, currentMap: 1, chars: new Map(), myCharIndex: 0, _marcaDeMapa: 0,
    dying: new Set(), emisores: new Map(), emisoresApagados: new Set(), cambiosDeBloqueo: new Map(),
    soltarHojasQueNadieUsa() {}, limpiarSuelo() {}, armarBloqueos() {}, mostrarCartelDeMapa() {}, ponerMusica() {}, draw() {},
    // Cada pedido queda colgado hasta que el test lo contesta, para poder elegir el orden en que llegan.
    fetch(url) { return new Promise((ok) => pedidos.push({ url, contestar: (cuerpo) => ok({ ok: true, json: async () => cuerpo }) })); },
  });
  vm.runInContext([c.constante('urlDelMapa'), c.funcion('recargarSiEsPropio'), c.funcion('loadMap')].join('\n'), ctx);
  const correr = (codigo) => vm.runInContext(codigo, ctx);
  const esperar = () => new Promise((r) => setTimeout(r, 0));

  assert.equal(correr('urlDelMapa(34)'), './assets/map34.json');
  correr('mapasPropios = new Set([34])');
  assert.equal(correr('urlDelMapa(34)'), './api/mapas/map34.json');
  assert.equal(correr('urlDelMapa(1)'), './assets/map1.json');

  // El arranque: loadMap(1) sale antes de la config; la config dice que el 1 es propio; el original llega ÚLTIMO.
  correr('mapasPropios = new Set(); map = null; currentMap = 0; loadMap(1)');
  correr('mapasPropios = new Set([1]); recargarSiEsPropio()');
  assert.deepEqual(pedidos.map((p) => p.url), ['./assets/map1.json', './api/mapas/map1.json']);
  pedidos[1].contestar({ de: 'propio' }); await esperar();
  pedidos[0].contestar({ de: 'original' }); await esperar();
  assert.equal(correr('map && map.de'), 'propio', 'el dibujo original que llega tarde pisó al propio');

  // Y en el orden de siempre (el original primero) también termina el propio.
  pedidos.length = 0;
  correr('mapasPropios = new Set(); map = null; currentMap = 0; loadMap(1)');
  correr('mapasPropios = new Set([1]); recargarSiEsPropio()');
  pedidos[0].contestar({ de: 'original' }); await esperar();
  pedidos[1].contestar({ de: 'propio' }); await esperar();
  assert.equal(correr('map && map.de'), 'propio');

  // Quién llama: la config del arranque llena la lista y vuelve a pedir el mapa actual; la de la reconexión recarga la página
  // si la lista cambió (el server reiniciado con otra carpeta mapas/).
  assert.match(c.script, /mapasPropios = new Set\(cfg\.mapasPropios\.filter\(Number\.isInteger\)\); recargarSiEsPropio\(\);/);
  assert.match(c.script, /if \(cfg && Array\.isArray\(cfg\.mapasPropios\) && !mismosMapasPropios\(cfg\.mapasPropios\)\) \{[^}]*location\.reload\(\);/);
  vm.runInContext(c.constante('mismosMapasPropios'), ctx);
  correr('mapasPropios = new Set([1, 34])');
  assert.equal(correr('mismosMapasPropios([34, 1])'), true);
  assert.equal(correr('mismosMapasPropios([34])'), false);
  assert.equal(correr('mismosMapasPropios([1, 34, 7])'), false);
  assert.equal(correr('mismosMapasPropios([])'), false);

  // Un mapa que no es propio no se vuelve a pedir.
  pedidos.length = 0;
  correr('mapasPropios = new Set([34]); recargarSiEsPropio()');
  assert.equal(pedidos.length, 0);
}

// ── EL EDITOR ────────────────────────────────────────────────────────────────────────────────────────────
{
  const e = piezas('./editor-mapas.html', /<script>([\s\S]*?)<\/script>/);
  const ctx = vm.createContext({ m: null, base: null, items: {}, indice: { mapas: [{ n: 1 }, { n: 2 }] } });
  vm.runInContext([e.constante('clave'), e.constante('conVez'), e.funcion('problemas'), e.funcion('revisar')].join('\n'), ctx);
  const correr = (codigo) => vm.runInContext(codigo, ctx);
  ctx.m = {
    numero: 1, nuevo: false, xmin: 1, ymin: 1, w: 100, h: 100,
    ground: Array.from({ length: 100 }, () => Array(100).fill(1)),
    objects: [], decorations: [], roofs: [], objetos: [], luces: [], particulas: [], triggers: [],
    blocked: [[5, 5], [6, 6]], exits: [[5, 5, 2, 50, 50]], npcs: [[6, 6, 10]], info: { name: 'Prueba' },
  };
  // Lo que el mapa ya traía (una salida y una criatura sobre bloqueos) no se avisa.
  correr('base = problemas(m)');
  assert.deepEqual([...correr('revisar()')], []);
  // Una segunda criatura en la misma baldosa bloqueada, sí.
  ctx.m.npcs.push([6, 6, 11]);
  assert.deepEqual([...correr('revisar()')], ['1 criatura(s) nacen sobre una baldosa bloqueada: no se van a poder mover.']);
  // Una salida nueva sobre otro bloqueo, también.
  ctx.m.exits.push([6, 6, 2, 50, 50]);
  assert.ok(correr('revisar()').some((a) => a.startsWith('1 salida(s) sobre baldosas bloqueadas')));
  // Sin base (mapa nuevo, archivo abierto, borrador viejo) se avisa todo.
  correr('base = null');
  const todo = correr('revisar()');
  assert.ok(todo.includes('2 criatura(s) nacen sobre una baldosa bloqueada: no se van a poder mover.'), todo.join(' | '));
  assert.ok(todo.includes('2 salida(s) sobre baldosas bloqueadas: nadie las va a poder pisar.'), todo.join(' | '));

  // Quién arranca sin base: el mapa nuevo, el borrador sin base y el archivo abierto.
  const usar = e.funcion('usarMapa');
  assert.match(usar, /mapa\.nuevo \|\| conCambios \|\| revisarTodo \? null : problemas\(mapa\)/);
  assert.match(e.funcion('abrirArchivo'), /usarMapa\(mapa, \{ revisarTodo: true \}\)/);
}

console.log('check-mapas-propios: el cliente pide los mapas propios por su ruta y el editor avisa sólo lo nuevo');
