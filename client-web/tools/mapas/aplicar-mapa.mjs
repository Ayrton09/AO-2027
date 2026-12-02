// APLICA UN MAPA DEL EDITOR AL JUEGO. Toma el archivo que exporta el editor de mapas (formato "ao2027-mapa") y escribe
// todo lo que el juego lee de ese mapa: el mapN.json del cliente y sus filas en los seis JSON de la data del servidor
// (MapTerrain, MapExits, MapTriggers, MapObjects, MapSpawns y MapInfo).
//
// Cada archivo se vuelve a escribir CON SU MISMO FORMATO (los de una línea por mapa siguen así; los compactos, compactos; el
// mapN.json con las tildes escapadas como lo deja Python), así que el diff del commit es sólo el mapa tocado. Lo comprueba
// `test-aplicar-mapa.mjs`: leer y reescribir sin cambios devuelve los mismos bytes.
//
// Uso:  node client-web/tools/mapas/aplicar-mapa.mjs <archivo.json> [--forzar]
//       --forzar  deja pisar un mapa que ya existe con uno marcado como nuevo.
//
// Después de aplicar, correr la puerta: un mapa nuevo o cambiado es data del mundo.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const AQUI = path.dirname(fileURLToPath(import.meta.url));
export const RAIZ = path.resolve(AQUI, '..', '..', '..');
const LADO = 100;
// El agua del original (General.bas:138 HayAgua): capa 1 en estos rangos y capa 2 vacía. Igual que extract_terrain.py.
const RANGOS_DE_AGUA = [[1505, 1520], [5665, 5680], [13547, 13562]];
// Las baldosas bajo techo del cliente: triggers 1, 2, 4, 7 y de 20 en adelante (decode_map.py).
const esBajoTecho = (t) => t === 1 || t === 2 || t === 4 || t === 7 || t >= 20;

// ── LEER Y ESCRIBIR CON EL MISMO FORMATO ─────────────────────────────────────────────────────────────────
// Python json.dumps con separators=(",",":"): números enteros y cadenas con las mismas comillas que JSON.stringify. La única
// diferencia es `ensure_ascii`, que escapa lo que no es ASCII; el mapN.json del cliente sale así y la data no.
const escaparNoAscii = (s) => s.replace(/[\u007f-￿]/g, (c) => '\\u' + c.charCodeAt(0).toString(16).padStart(4, '0'));
export const compacto = (v, ascii = false) => (ascii ? escaparNoAscii(JSON.stringify(v)) : JSON.stringify(v));

/** Lee un JSON de la data y anota su formato: "lineas" ({ + una línea por clave + }) o "compacto" (todo en una línea). */
export function leerTabla(ruta) {
  const texto = fs.readFileSync(ruta, 'utf8');
  const nl = texto.includes('\r\n') ? '\r\n' : '\n';
  const formato = /^\{\r?\n/.test(texto) ? 'lineas' : 'compacto';
  return { datos: JSON.parse(texto), formato, nl, alFinal: texto.endsWith('\n') };
}

// Las claves de un objeto JS que parecen números se recorren en orden numérico, no en el del archivo. La data tiene las
// claves ordenadas como texto en algunos archivos ("1", "100", "101"…), así que para no reordenar nada se lleva el orden
// aparte, en un Map.
function comoMapa(texto) {
  const orden = [];
  const re = /"(\d+|meta)"\s*:/g;
  // Sólo las claves del primer nivel: alcanza con las que abren cada valor de la tabla, que es lo único que hay.
  let profundidad = 0, enCadena = false;
  for (let i = 0; i < texto.length; i++) {
    const c = texto[i];
    if (enCadena) { if (c === '\\') i++; else if (c === '"') enCadena = false; continue; }
    if (c === '"') {
      if (profundidad === 1) {
        re.lastIndex = i;
        const m = re.exec(texto);
        if (m && m.index === i) orden.push(m[1]);
      }
      enCadena = true;
      continue;
    }
    if (c === '{' || c === '[') profundidad++;
    else if (c === '}' || c === ']') profundidad--;
  }
  return orden;
}

export function leerTablaOrdenada(ruta) {
  const t = leerTabla(ruta);
  const texto = fs.readFileSync(ruta, 'utf8');
  const orden = comoMapa(texto);
  const m = new Map(orden.map((k) => [k, t.datos[k]]));
  return { ...t, mapa: m };
}

export function escribirTablaOrdenada(t) {
  const claves = [...t.mapa.keys()];
  const valor = (k) => t.mapa.get(k);
  if (t.formato === 'compacto') return '{' + claves.map((k) => JSON.stringify(k) + ':' + compacto(valor(k))).join(',') + '}' + (t.alFinal ? t.nl : '');
  const lineas = claves.map((k) => '  ' + JSON.stringify(k) + ': ' + compacto(valor(k)));
  return '{' + t.nl + lineas.join(',' + t.nl) + t.nl + '}' + (t.alFinal ? t.nl : '');
}

// ── DE MAPA DEL EDITOR A LO QUE LEE EL JUEGO ─────────────────────────────────────────────────────────────
function bitsABase64(baldosas, xmin, ymin) {
  const buf = Buffer.alloc((LADO * LADO) / 8);
  for (const [x, y] of baldosas) {
    const gx = x - xmin, gy = y - ymin;
    if (gx < 0 || gy < 0 || gx >= LADO || gy >= LADO) continue;
    const i = gy * LADO + gx;
    buf[i >> 3] |= 1 << (i & 7);
  }
  return buf.toString('base64');
}

function agua(m) {
  const capa2 = new Set((m.objects || []).map(([x, y]) => x + ',' + y));
  const r = [];
  for (let gy = 0; gy < m.h; gy++)
    for (let gx = 0; gx < m.w; gx++) {
      const g = m.ground[gy][gx], x = m.xmin + gx, y = m.ymin + gy;
      if (RANGOS_DE_AGUA.some(([lo, hi]) => g >= lo && g <= hi) && !capa2.has(x + ',' + y)) r.push([x, y]);
    }
  return r;
}

/** El primer número de un valor del obj.dat, ignorando el comentario que a veces trae pegado (como decode_map.py). */
const enteroAlFrente = (v) => { const m = /^\s*(\d+)/.exec(String(v ?? '')); return m ? Number(m[1]) : 0; };

export function grhDeLosObjetos(objJson) {
  const r = new Map();
  for (const e of objJson.OBJ || []) { const g = enteroAlFrente(e.GrhIndex); if (g) r.set(Number(e._index), g); }
  return r;
}

export function validar(m, catalogos = null) {
  const errores = [];
  if (!m || m.formato !== 'ao2027-mapa') errores.push('no es un archivo del editor de mapas de AO 2027');
  else {
    if (!Number.isInteger(m.numero) || m.numero < 1 || m.numero > 32000) errores.push('el número de mapa no es válido');
    if (m.w !== LADO || m.h !== LADO || m.xmin !== 1 || m.ymin !== 1) errores.push('el mapa tiene que ser de 100x100 empezando en 1,1');
    if (!Array.isArray(m.ground) || m.ground.length !== m.h || m.ground.some((f) => !Array.isArray(f) || f.length !== m.w))
      errores.push('la capa del suelo no tiene 100x100 baldosas');
    else if (m.ground.some((f) => f.some((g) => !Number.isInteger(g) || g < 0))) errores.push('hay baldosas del suelo con un gráfico que no es un número');
    if (!m.info || typeof m.info.name !== 'string' || (m.info.zone != null && typeof m.info.zone !== 'string'))
      errores.push('falta la ficha del mapa (nombre, zona…) o tiene valores que no son texto');
    // Lo que el mapa YA TRAÍA se acepta tal cual: la data del juego tiene salidas y objetos raros que el juego tolera (ignora un
    // objeto que no existe, por ejemplo), y rechazarlos dejaría ese mapa sin poder editarse. Se revisa lo nuevo o cambiado.
    const previo = (lista, e) => !!(catalogos && catalogos[lista] && catalogos[lista].has(JSON.stringify(e)));
    const enteros = (lista, n) => (lista || []).every((e) => Array.isArray(e) && e.length >= n && e.slice(0, n).every(Number.isInteger));
    for (const [que, lista, n] of [['capa 2', m.objects, 3], ['capa 3', m.decorations, 3], ['techos', m.roofs, 3], ['bloqueos', m.blocked, 2],
      ['triggers', m.triggers, 3], ['salidas', m.exits, 5], ['objetos', m.objetos, 4], ['criaturas', m.npcs, 3]])
      if (!enteros(lista, n)) errores.push(`hay ${que} con datos que no son números`);
    if (catalogos) {
      const objeto = (m.objetos || []).find((o) => !catalogos.objetos.has(o[2]) && !previo('objetosPrevios', o));
      if (objeto) errores.push(`el objeto ${objeto[2]} (en ${objeto[0]},${objeto[1]}) no existe en el juego`);
      const criatura = (m.npcs || []).find((c) => !catalogos.criaturas.has(c[2]) && !previo('criaturasPrevias', c));
      if (criatura) errores.push(`la criatura ${criatura[2]} (en ${criatura[0]},${criatura[1]}) no existe en el juego`);
    }
    const enRango = (x, y) => Number.isInteger(x) && Number.isInteger(y) && x >= 1 && y >= 1 && x <= 100 && y <= 100;
    for (const [que, lista] of [['objetos', m.objetos], ['criaturas', m.npcs], ['salidas', m.exits], ['bloqueos', m.blocked], ['triggers', m.triggers]])
      for (const e of lista || []) if (!enRango(e[0], e[1])) { errores.push(`hay ${que} fuera del mapa (${e[0]},${e[1]})`); break; }
    for (const e of m.exits || [])
      if (!previo('salidasPrevias', e) && (!(e[2] >= 1) || !enRango(e[3], e[4]))) { errores.push(`una salida en ${e[0]},${e[1]} no lleva a un lugar válido`); break; }
  }
  return errores;
}

/** Los catálogos del juego para validar: qué objetos y qué criaturas existen. */
export function catalogosDe(raiz = RAIZ) {
  const data = path.join(raiz, 'gamedata');
  const objJson = JSON.parse(fs.readFileSync(path.join(data, 'obj.json'), 'utf8'));
  const npcJson = JSON.parse(fs.readFileSync(path.join(data, 'NPCs.json'), 'utf8'));
  return {
    objJson,
    objetos: new Set((objJson.OBJ || []).map((e) => Number(e._index))),
    criaturas: new Set((Object.values(npcJson).find(Array.isArray) || []).map((e) => Number(e._index))),
  };
}

/** Aplica el mapa. Devuelve la lista de archivos que cambió. `raiz` permite probarlo sobre una copia. */
export function aplicar(m, { raiz = RAIZ, forzar = false } = {}) {
  const data = path.join(raiz, 'gamedata');
  const catalogos = catalogosDe(raiz);
  const objJson = catalogos.objJson;
  const n = String(m.numero);
  const fila = (archivo) => leerTablaOrdenada(path.join(data, archivo)).mapa.get(n) || [];
  const comoClaves = (lista) => new Set(lista.map((e) => JSON.stringify(e)));
  catalogos.salidasPrevias = comoClaves(fila('MapExits.json'));
  catalogos.objetosPrevios = comoClaves(fila('MapObjects.json'));
  catalogos.criaturasPrevias = comoClaves(fila('MapSpawns.json'));
  const errores = validar(m, catalogos);
  if (errores.length) throw new Error(errores.join('; '));
  const rutaCliente = path.join(raiz, 'client-web', 'assets', `map${n}.json`);
  const info = leerTablaOrdenada(path.join(data, 'MapInfo.json'));
  if (m.nuevo && info.mapa.has(n) && !forzar)
    throw new Error(`el mapa ${n} ya existe y el archivo dice que es nuevo; para pisarlo, --forzar`);

  const grhDe = grhDeLosObjetos(objJson);
  const triggers = (m.triggers || []).filter((t) => t[2]);
  const cambiados = [];
  const guardar = (ruta, texto) => {
    const antes = fs.existsSync(ruta) ? fs.readFileSync(ruta, 'utf8') : null;
    if (antes === texto) return;
    fs.writeFileSync(ruta, texto);
    cambiados.push(path.relative(raiz, ruta));
  };

  // El mapN.json del cliente: se parte del que hay (si hay) para no perder ninguna clave que el editor no conozca.
  const previo = fs.existsSync(rutaCliente) ? JSON.parse(fs.readFileSync(rutaCliente, 'utf8')) : {};
  const cliente = {
    ...previo,
    xmin: m.xmin, ymin: m.ymin, w: m.w, h: m.h, ground: m.ground,
    objects: m.objects || [], decorations: m.decorations || [], roofs: m.roofs || [],
    objs: (m.objetos || []).filter(([, , o]) => grhDe.has(o)).map(([x, y, o]) => [x, y, grhDe.get(o)]),
    bajoTecho: triggers.filter((t) => esBajoTecho(t[2])).map(([x, y]) => [x, y]),
    luces: m.luces || [], particulas: m.particulas || [],
    npcs: m.npcs || [], exits: m.exits || [], blocked: m.blocked || [],
    name: m.info.name, zone: m.info.zone, baseLight: m.info.baseLight ?? 0, music: m.info.music ?? '',
  };
  if (m.letterGrh) cliente.letterGrh = m.letterGrh; else delete cliente.letterGrh;
  guardar(rutaCliente, compacto(cliente, true));

  // Las tablas del servidor. Un mapa sin nada en una tabla no tiene fila en ella (así vienen las del juego), salvo MapTerrain:
  // ahí tienen fila los 863, y para el servidor un mapa sin fila de terreno NO EXISTE (GameData.MapExists).
  const poner = (archivo, valor, vacio) => {
    const ruta = path.join(data, archivo);
    const t = leerTablaOrdenada(ruta);
    if (vacio) t.mapa.delete(n); else t.mapa.set(n, valor);
    guardar(ruta, escribirTablaOrdenada(t));
  };
  const aguas = agua(m), bloqueos = m.blocked || [];
  poner('MapTerrain.json', { w: bitsABase64(aguas, m.xmin, m.ymin), b: bitsABase64(bloqueos, m.xmin, m.ymin) }, false);
  poner('MapExits.json', m.exits || [], !(m.exits || []).length);
  poner('MapTriggers.json', triggers, !triggers.length);
  poner('MapObjects.json', m.objetos || [], !(m.objetos || []).length);
  poner('MapSpawns.json', m.npcs || [], !(m.npcs || []).length);
  const ficha = {
    name: m.info.name, zone: m.info.zone || 'CAMPO', terrain: m.info.terrain || 'BOSQUE',
    battleMode: m.info.battleMode ?? 0, baseLight: m.info.baseLight ?? 0, music: m.info.music ?? '', pk: !!m.info.pk,
  };
  poner('MapInfo.json', ficha, false);
  return cambiados;
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const args = process.argv.slice(2);
  const archivo = args.find((a) => !a.startsWith('--'));
  if (!archivo) { console.error('Uso: node client-web/tools/mapas/aplicar-mapa.mjs <archivo.json> [--forzar]'); process.exit(2); }
  try {
    const m = JSON.parse(fs.readFileSync(archivo, 'utf8'));
    const cambiados = aplicar(m, { forzar: args.includes('--forzar') });
    console.log(`Mapa ${m.numero} (${m.info.name}) aplicado. ${cambiados.length ? 'Cambiaron:\n  ' + cambiados.join('\n  ') : 'No cambió nada.'}`);
    if (m.nuevo) console.log('Es un mapa nuevo: para llegar a él hace falta una salida desde otro mapa, y no figura en el mapa del mundo.');
  } catch (e) {
    console.error('No se aplicó: ' + e.message);
    process.exit(1);
  }
}
