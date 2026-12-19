// LOS MAPAS PROPIOS DEL SERVER, del lado del cliente y del editor. Se corren las funciones reales de index.html y de
// editor-mapas.html (sacadas con la API de TypeScript, como check-interacciones.mjs) con lo mínimo alrededor:
// - el cliente pide un mapa propio por api/mapas/ y los demás por assets/;
// - si el primer mapa resulta propio cuando llega la config, el dibujo que queda es el propio aunque el original llegue después;
// - la revisión del editor no avisa lo que el mapa ya traía, sí lo que se agrega (también una segunda criatura en la misma
//   baldosa), y un mapa nuevo o un archivo abierto se revisan enteros;
// - la revisión avisa el agua que pasó a tierra y la tierra que pasó a agua, con la misma regla de agua que el juego.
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
    mapasPropios: new Set(), map: null, currentMap: 1, espectador: null, chars: new Map(), myCharIndex: 0, _marcaDeMapa: 0,
    dying: new Set(), emisores: new Map(), emisoresApagados: new Set(), cambiosDeBloqueo: new Map(),
    soltarHojasQueNadieUsa() {}, limpiarSuelo() {}, armarBloqueos() {}, mostrarCartelDeMapa() {}, ponerMusica() {}, draw() {},
    // Cada pedido queda colgado hasta que el test lo contesta, para poder elegir el orden en que llegan.
    fetch(url) { return new Promise((ok) => pedidos.push({ url, contestar: (cuerpo) => ok({ ok: true, json: async () => cuerpo }) })); },
  });
  vm.runInContext([c.constante('urlDelMapa'), c.funcion('recargarSiEsPropio'), c.funcion('cambioElMapaVisible'), c.funcion('loadMap')].join('\n'), ctx);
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
  vm.runInContext([e.constante('clave'), e.constante('conVez'), e.constante('RANGOS_DE_AGUA'), e.constante('esPisoDeAgua'),
    e.funcion('problemas'), e.funcion('revisar')].join('\n'), ctx);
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

  // EL AGUA: la misma regla en el editor, el cliente, el aplicador y el server.
  const rangos = (texto) => JSON.stringify([...texto.matchAll(/(\d+), (\d+)/g)].map((r) => [+r[1], +r[2]]));
  const delEditor = rangos(e.constante('RANGOS_DE_AGUA'));
  assert.equal(delEditor, '[[1505,1520],[5665,5680],[13547,13562]]');
  assert.equal(rangos(piezas('./index.html', /<script type="module">([\s\S]*?)<\/script>/).constante('RANGOS_DE_AGUA')), delEditor);
  assert.equal(rangos(readFileSync(new URL('./tools/mapas/aplicar-mapa.mjs', import.meta.url), 'utf8').match(/const RANGOS_DE_AGUA = (.*);/)[1]), delEditor);
  assert.equal(rangos(readFileSync(new URL('../server/src/CoverAO.Server/Data/MapasPropios.cs', import.meta.url), 'utf8').match(/RangosDeAgua = \{(.*)\};/)[1]), delEditor);

  ctx.m.npcs.length = 1; ctx.m.exits.length = 1;
  for (let x = 10; x < 14; x++) ctx.m.ground[19][x] = 1505;   // (11..14, 20): agua
  ctx.m.objects.push([14, 20, 7]);                            // con capa 2 encima (un muelle) es tierra
  correr('base = problemas(m)');
  assert.deepEqual(JSON.parse(correr('JSON.stringify([...base.agua])')), ['11,20', '12,20', '13,20']);
  assert.deepEqual([...correr('revisar()')], [], 'un mapa sin tocar no avisa nada del agua');
  ctx.m.ground[19][9] = 1505;     // (10,20): tierra → agua
  ctx.m.ground[19][10] = 1;       // (11,20): agua → tierra
  ctx.m.ground[19][11] = 13290;   // (12,20): el piso de tierra del hielo, también tierra
  const agua = correr('revisar()');
  assert.ok(agua.includes('2 baldosa(s) que eran agua ahora son tierra: se va a poder caminar por ahí y el barco no pasa. Prendé la capa Agua para verlas.'), agua.join(' | '));
  assert.ok(agua.includes('1 baldosa(s) que eran tierra ahora son agua: no se va a poder caminar, hace falta barco. Prendé la capa Agua para verlas.'), agua.join(' | '));
  // Sacar el muelle vuelve agua a la baldosa de abajo.
  ctx.m.objects.length = 0;
  assert.ok(correr('revisar()').some((a) => a.startsWith('2 baldosa(s) que eran tierra ahora son agua')));
  // Un borrador de antes de esto (base sin agua) no avisa nada del agua.
  correr('delete base.agua');
  assert.ok(!correr('revisar()').some((a) => a.includes('agua')));

  // PINTAR AGUA DEJA AGUA: el agua común es animada y la paleta sólo tiene sus cuadros sueltos (324..339), que el juego toma
  // como tierra. Con el gráfico real del juego: elegir el animado o su primer cuadro pinta la textura animada entera.
  const t = vm.createContext({ atlas: JSON.parse(readFileSync(new URL('./assets/grh.json', import.meta.url), 'utf8')).grh });
  vm.runInContext(['var TILE = 32;', e.constante('clave'), e.constante('RANGOS_DE_AGUA'), e.constante('esPisoDeAgua'),
    e.constante('comoPiso'), e.funcion('grhEstatico'), e.funcion('indexarGraficos'), e.funcion('texturaDe'), 'indexarGraficos();'].join('\n'), t);
  const bloque = (g) => JSON.parse(vm.runInContext(`JSON.stringify(texturaDe(${g}).bloque.flat())`, t));
  const esAgua = (g) => vm.runInContext(`esPisoDeAgua(${g})`, t);
  for (const g of [1505, 1512, 324, 331]) {
    const pinta = vm.runInContext(`comoPiso(${g})`, t);   // lo que deja elegir en la paleta
    assert.ok(esAgua(pinta), `elegir el ${g} en la paleta pinta ${pinta}`);
    assert.equal(bloque(pinta).length, 16, `textura de ${g}`);
    assert.ok(bloque(pinta).every(esAgua), `pintar el ${g} como textura deja tierra: ${bloque(pinta)}`);
  }
  assert.equal(vm.runInContext('comoPiso(324)', t), 1505);
  assert.equal(vm.runInContext('comoPiso(1505)', t), 1505);
  // El clic derecho copia tal cual: un cuadro suelto de un mapa del original sigue siendo su textura de cuadros.
  assert.deepEqual(bloque(324), Array.from({ length: 16 }, (_, i) => 324 + i));
  assert.match(e.script, /elegirGrh\(m\.ground\[y - m\.ymin\]\[x - m\.xmin\], x, y, true\)/, 'el clic derecho del piso tiene que copiar tal cual');
  // Lo elegido en la paleta con otra capa se traduce al pasar a Suelo; lo copiado con el clic derecho, no.
  assert.match(e.funcion('elegirHerramienta'), /if \(h === 'suelo' && grhElegido && !elegidoTalCual && comoPiso\(grhElegido\) !== grhElegido\) \{ const goma = \$\('goma'\)\.checked; elegirGrh\(grhElegido\); \$\('goma'\)\.checked = goma; \}/);
  assert.match(e.funcion('elegirGrh'), /elegidoTalCual = talCual;/);
  // Un cuadro que ya es agua no se cambia por un animado que no lo es.
  assert.equal(vm.runInContext('comoPiso(5676)', t), 5676);
  // El hielo: la textura tiene tres baldosas que el original no cuenta como agua (13544..13546).
  assert.deepEqual(bloque(13550).filter((g) => !esAgua(g)), [13544, 13545, 13546]);
}

console.log('check-mapas-propios: el cliente pide los mapas propios por su ruta y el editor avisa sólo lo nuevo, también el agua cambiada');
