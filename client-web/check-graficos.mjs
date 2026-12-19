// ¿Está DEFINIDO todo lo que el juego puede dibujar, y existe su lámina?
//
// `check-assets.mjs` mira si los ARCHIVOS están. Esto mira lo otro: que cada índice de gráfico que la data
// nombra —el cuerpo de una criatura, la cabeza, el casco, el arma, el escudo, un efecto, un cuadro de
// animación— tenga entrada en `grh.json`, y que la lámina que esa entrada pide exista en `assets/graficos`.
//
// Por qué hace falta: por el protocolo un `CharacterCreate(body=250)` sale perfecto aunque el cuerpo 250 no
// esté definido — el jugador ve un hueco. Es el mismo agujero que dejó el juego mudo, del lado de la imagen:
// los tests miran bytes, y por los bytes esto pasa siempre.
//
// LO ALCANZABLE ES LO QUE IMPORTA. La data del install trae 45 referencias rotas que NO usa nadie: ocho
// cuerpos, un arma, un escudo y varios efectos apuntan a gráficos que EL ORIGINAL TAMPOCO define (medido
// parseando su `graficos.ind`: 26167 entradas y el archivo consumido entero, o sea que no es pérdida del
// transcode). Ninguna la alcanza un NPC, una raza, un objeto ni un hechizo. Un check que grita por esas 45
// es un check que nadie mira, así que se listan aparte y sólo se pone rojo lo que un jugador puede ver.
//
// QUIÉN ALCANZA UN EFECTO NO SE DECIDE SÓLO EN LA DATA. Los hechizos dicen cuál piden, pero hay cuatro que
// salen del CÓDIGO —el fogonazo de aparición que se ve en cada login, el del golpe, el de la sangre, el del
// veneno— y no los nombra ningún hechizo. Contándolos sólo por la data quedaban del lado de "no los usa
// nadie", así que romperlos NO ponía rojo esto: medido apuntando el efecto 1 a un gráfico inexistente, el
// check seguía diciendo OK. Ahora los índices del código se derivan leyendo los `CreateFX(...)` del propio
// servidor, que es la misma lección del extractor de sonidos: una lista a mano se queda vieja justo el día
// que haría falta.
//
// Y SE MIRA EL SENTIDO CONTRARIO, que no lo miraba nada: un índice que el server MANDA y `fx.json` no
// DEFINE no aparecía por ningún lado, porque el recorrido arranca en `fx.json`. El cliente no dibuja nada
// ahí —como el original— y el jugador se queda sin el efecto: mudo, como el `PlayWave` sin su `.wav`.
//
// Correr:  node check-graficos.mjs
import { readFileSync, existsSync, readdirSync, statSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { basename, dirname, join } from 'node:path';

const AQUI = dirname(fileURLToPath(import.meta.url));
const A = join(AQUI, 'assets');
const GD = join(AQUI, '..', 'gamedata');
const leer = (p) => JSON.parse(readFileSync(join(A, p), 'utf8'));
const leerGd = (p) => JSON.parse(readFileSync(join(GD, p), 'utf8'));
const ent = (v) => { const m = /^\s*(-?\d+)/.exec(String(v ?? '')); return m ? +m[1] : 0; };
const baja = (o) => Object.fromEntries(Object.entries(o).map(([k, v]) => [k.toLowerCase(), v]));

const grh = leer('grh.json').grh;
const laminas = new Set(readdirSync(join(A, 'graficos')));

// --- QUIÉN USA QUÉ: se deriva de la data, nunca a mano ------------------------------------------------
const usa = { cuerpo: new Set(), cabeza: new Set(), casco: new Set(), arma: new Set(), escudo: new Set(), efecto: new Set() };
for (const n of leerGd('NPCs.json').NPC) {
  if (!n || typeof n !== 'object') continue;
  const d = baja(n);
  usa.cuerpo.add(ent(d.body)); usa.cabeza.add(ent(d.head));
  usa.casco.add(ent(d.cascoanim)); usa.arma.add(ent(d.weaponanim)); usa.escudo.add(ent(d.shieldanim));
}
for (const o of leerGd('obj.json').OBJ) {
  if (!o || typeof o !== 'object') continue;
  const d = baja(o), tipo = ent(d.objtype), anim = ent(d.animacion ?? d.anim);
  if (tipo === 2) usa.arma.add(anim);
  else if (tipo === 4) usa.escudo.add(anim);
  else if (tipo === 16) usa.casco.add(anim);
  else if (tipo === 3) usa.cuerpo.add(ent(d.numropaje));
}
const hech = leerGd('Hechizos.json');
const fxDeHechizo = new Map();          // índice de efecto -> el hechizo que lo pide
for (const h of Object.values(hech).find(Array.isArray) || []) {
  if (!h || typeof h !== 'object') continue;
  const d = baja(h), f = ent(d.fxgrh ?? d.fx);
  usa.efecto.add(f);
  if (f && !fxDeHechizo.has(f)) fxDeHechizo.set(f, `el hechizo ${ent(d._index)} "${d.nombre}"`);
}

// LOS EFECTOS QUE MANDA EL CÓDIGO, derivados del server y NO escritos a mano. Escribirlos a mano es el
// defecto que dejó el juego mudo: el extractor de sonidos tenía los ids del código cableados, y el del
// fuego se agregó sin que nadie lo notara. Acá se leen los `CreateFX(...)` del propio servidor.
//
// Sin esto, los cuatro efectos que sólo salen del código —entre ellos el FOGONAZO DE APARICIÓN, que se ve
// en cada login— quedaban clasificados como "no los usa nadie": romperlos no ponía rojo este check.
const SERVER = join(AQUI, '..', 'server', 'src', 'CoverAO.Server');
if (!existsSync(SERVER)) {
  console.error(`FALLO: no está ${SERVER}; el barrido de efectos del código no puede leer nada. Revisá la ruta, no el juego`);
  process.exit(1);
}
const fuentesCs = [];
(function juntar(dir) {
  for (const f of readdirSync(dir)) {
    const ruta = join(dir, f);
    if (statSync(ruta).isDirectory()) { if (f !== 'obj' && f !== 'bin') juntar(ruta); }
    else if (f.endsWith('.cs')) fuentesCs.push(ruta);
  }
})(SERVER);

const constantes = new Map();
for (const ruta of fuentesCs) {
  const t = readFileSync(ruta, 'utf8');
  for (const m of t.matchAll(/const\s+short\s+(\w+)\s*=\s*(\d+)/g)) constantes.set(m[1], +m[2]);
  for (const m of t.matchAll(/(\w+)\s*=\s*(\d+)\s*[,;]/g))
    if ((m[1].startsWith('Fx') || m[1].startsWith('Particula')) && !constantes.has(m[1])) constantes.set(m[1], +m[2]);
}

const fxDelCodigo = new Map();          // índice de efecto -> dónde se manda
for (const ruta of fuentesCs) {
  readFileSync(ruta, 'utf8').split('\n').forEach((linea, i) => {
    const l = linea.trim();
    if (l.startsWith('//') || !l.includes('CreateFX(')) return;
    for (const m of l.matchAll(/CreateFX\(\s*[^,]+,\s*(?:\(short\)\s*)?([A-Za-z_]\w*|\d+)/g)) {
      const tok = m[1];
      const id = /^\d+$/.test(tok) ? +tok : constantes.get(tok);
      if (id === undefined) continue;   // sale de la DATA (spell.FxGrh, municion.Snd2): se cubre aparte
      if (!id) continue;                // 0 = APAGAR el efecto (al dejar de meditar), no es un índice
      usa.efecto.add(id);
      if (!fxDelCodigo.has(id)) fxDelCodigo.set(id, `${basename(ruta)}:${i + 1}`);
    }
  });
}

// La MUNICIÓN equipada manda su `Snd2` como índice de efecto, no como sonido (VB6 SistemaCombate.bas:918,
// `CreateFX(npc, ObjData(Municion).Snd2, 0)`). En este install ninguna de las once flechas lo trae, así que
// hoy no aporta ninguno; se deriva igual para que entre solo el día que una flecha lo traiga.
const fxDeMunicion = new Map();
for (const o of leerGd('obj.json').OBJ) {
  if (!o || typeof o !== 'object') continue;
  const d = baja(o);
  if (ent(d.objtype) !== 32) continue;  // otFlechas (Declares.bas:610)
  const f = ent(d.snd2);
  if (!f) continue;
  usa.efecto.add(f);
  if (!fxDeMunicion.has(f)) fxDeMunicion.set(f, `la munición "${d.name ?? d.nombre}"`);
}
// Lo que puede tener un JUGADOR sale de la pantalla de creación (cuerpos y cabezas por raza y género).
for (const m of JSON.stringify(leer('creacion.json')).matchAll(/\d+/g)) {
  usa.cuerpo.add(+m[0]); usa.cabeza.add(+m[0]);
}

// --- EL RECORRIDO -------------------------------------------------------------------------------------
// ROTO EN EL ORIGINAL TAMBIEN, y por eso no pone rojo: el efecto 44 (el del hechizo Tornado) apunta al
// grafico 16230, que NO esta en el `graficos.ind` del original -- ni el ni ninguno de sus vecinos
// (medido: 16225..16235, todos ausentes). O sea que el Tornado tampoco tiene animacion en el juego
// original. Nuestro cliente no se rompe: `drawFx` cae en el estallido generico cuando el grafico no
// existe. Se deja como esta, por la misma politica con la que se dejan las pistas 3-1 de los mapas Arena
// y el 896.png huerfano: fidelidad a la data del install.
const ROTAS_EN_EL_ORIGINAL = new Map([['efecto 44', 'el grh 16230 no existe en el graficos.ind original']]);

const rotas = [];      // alcanzables: el jugador ve el hueco
const muertas = [];    // nadie las usa (y el original tampoco las define)
let mirados = 0;
const dimensiones = new Map();
function tamano(p) {
  if (!dimensiones.has(p)) {
    const b = readFileSync(p);
    dimensiones.set(p, [b.readUInt32BE(16), b.readUInt32BE(20)]);
  }
  return dimensiones.get(p);
}
// Márgenes del atlas clásico. check-interacciones verifica el destino dibujado en ambas escalas.
const conMargen = new Map([
  [696, [178, 256]], [2215, [32, 31]], [21006, [64, 64]],
  [31788, [48, 35]], [31793, [48, 35]], [31798, [48, 35]], [31803, [48, 33]],
  [22303, [289, 297]], [22304, [289, 297]], [22305, [289, 297]],
]);

const verGrh = (idx, quien, alcanzable, vistos = new Set()) => {
  if (!idx) return;                       // 0 = "nada", es válido en la data del original
  mirados++;
  const conocida = [...ROTAS_EN_EL_ORIGINAL.keys()].some((k) => quien.startsWith(k));
  const anotar = (m) => (alcanzable && !conocida ? rotas : muertas).push(m);
  const g = grh[idx];
  if (!g) { anotar(`${quien}: el gráfico ${idx} no está definido en grh.json`); return; }
  if (g.frames) {
    if (vistos.has(idx)) return;          // corta un ciclo de animación, si lo hubiera
    vistos.add(idx);
    if (!g.frames.length) anotar(`${quien}: la animación ${idx} no tiene cuadros`);
    for (const f of g.frames) verGrh(f, `${quien} → cuadro de la animación ${idx}`, alcanzable, vistos);
    return;
  }
  if (g.file === undefined) { anotar(`${quien}: el gráfico ${idx} no tiene lámina ni cuadros`); return; }
  if (!laminas.has(`${g.file}.png`)) { anotar(`${quien}: el gráfico ${idx} pide la lámina ${g.file}.png, que no está`); return; }
  const [ancho, alto] = tamano(join(A, 'graficos', `${g.file}.png`));
  if (g.x < 0 || g.y < 0 || g.x + g.w > ancho || g.y + g.h > alto) {
    const margen = conMargen.get(+idx);
    if (!margen || Math.min(g.w, ancho - g.x) !== margen[0] || Math.min(g.h, alto - g.y) !== margen[1])
      anotar(`${quien}: el gráfico ${idx} desborda la lámina ${g.file} de ${ancho}×${alto}`);
  }
  if (!(g.w > 0 && g.h > 0)) anotar(`${quien}: el gráfico ${idx} mide ${g.w}x${g.h}`);
};

// Cuerpos: cuatro direcciones cada uno — es lo que se ve de cada personaje y cada criatura.
for (const [i, b] of Object.entries(leer('bodies.json').bodies))
  (b.walk || []).forEach((idx, d) => verGrh(idx, `cuerpo ${i} dirección ${d + 1}`, usa.cuerpo.has(+i)));

for (const [archivo, clave, nombre, quienUsa] of [
  ['heads.json', 'heads', 'cabeza', usa.cabeza], ['helmets.json', 'anims', 'casco', usa.casco],
  ['weapons.json', 'anims', 'arma', usa.arma], ['shields.json', 'anims', 'escudo', usa.escudo],
]) {
  for (const [i, e] of Object.entries(leer(archivo)[clave])) {
    const lista = Array.isArray(e) ? e : (e.walk || e.anims || []);
    lista.forEach((idx, d) => verGrh(idx, `${nombre} ${i} dirección ${d + 1}`, quienUsa.has(+i)));
  }
}

const efectos = leer('fx.json').fx;
for (const [i, e] of Object.entries(efectos))
  verGrh(Array.isArray(e) ? e[0] : e, `efecto ${i}`, usa.efecto.has(+i));

// EL SENTIDO CONTRARIO, que hasta acá no lo miraba nada. El recorrido de arriba va de `fx.json` HACIA
// AFUERA —"este efecto que está definido, ¿lo usa alguien?"—, así que un índice que el server MANDA y
// `fx.json` NO DEFINE le pasa por al lado: no está en el recorrido para empezar. El síntoma es mudo, igual
// que el `PlayWave` sin `.wav`: el cliente no dibuja nada —como el original con un índice que no existe— y
// el jugador se queda sin el efecto.
//
// COLGADO EN EL INSTALL, y por eso no pone rojo: el `fxs.ind` del original define 51 efectos y el hechizo
// 74 ("Animar a la naturaleza") pide el 57. La referencia ya viene rota de la data, no la rompió el
// transcode. El original además NUNCA la manda —allá la invocación es código muerto, su llamada está
// comentada (modHechizos.bas:710)—, mientras que acá la invocación se revivió a propósito, así que el 57
// sí sale. Se deja como está por la misma política que el efecto 44 del Tornado: fidelidad a la data.
const SIN_DEFINIR_CONOCIDOS = new Map([
  [57, 'lo pide el hechizo 74 "Animar a la naturaleza"; el fxs.ind del install llega hasta el 51'],
]);

const emitibles = new Map();            // índice de efecto -> quién lo manda
for (const [id, donde] of fxDelCodigo) emitibles.set(id, `lo manda ${donde}`);
for (const [id, quien] of fxDeHechizo) if (!emitibles.has(id)) emitibles.set(id, `lo pide ${quien}`);
for (const [id, quien] of fxDeMunicion) if (!emitibles.has(id)) emitibles.set(id, `lo pide ${quien}`);

// LAS PARTÍCULAS son el otro efecto que el server manda por índice, y fallan igual de calladas: el cliente
// no encuentra la definición y no dibuja nada. Los índices salen de tres lados —el `Particle` de un hechizo,
// los literales de los emisores, y `ParticleToLevel`, que devuelve el aura de meditación por nivel y facción.
// Los tres se derivan; ninguno se escribe a mano.
const particulas = leer('particles.json');
const partEmitibles = new Map();
for (const o of Object.values(hech).find(Array.isArray) || []) {
  if (!o || typeof o !== 'object') continue;
  const d = baja(o), q = ent(d.particle ?? d.particula);
  if (q && !partEmitibles.has(q)) partEmitibles.set(q, `lo pide el hechizo ${ent(d._index)} "${d.nombre}"`);
}
for (const ruta of fuentesCs) {
  const texto = readFileSync(ruta, 'utf8');
  texto.split('\n').forEach((linea, i) => {
    const l = linea.trim();
    if (l.startsWith('//') || !/Efecto(Char|Terreno)Particula\(/.test(l)) return;
    for (const m of l.matchAll(/Efecto(?:Char|Terreno)Particula\(\s*[^,]+,\s*(?:\(short\)\s*)?([A-Za-z_]\w*|\d+)/g)) {
      const tok = m[1];
      const id = /^\d+$/.test(tok) ? +tok : constantes.get(tok);
      if (!id) continue;              // sale de la data o de una función: se cubre aparte
      if (!partEmitibles.has(id)) partEmitibles.set(id, `lo manda ${basename(ruta)}:${i + 1}`);
    }
  });
  // `ParticleToLevel` elige el aura de meditación por nivel y facción: sus índices están en los `return`
  // del cuerpo, no en el llamador, así que se leen de ahí.
  const cuerpo = /int ParticleToLevel\(Player p\)\s*\{([\s\S]*?)\n    \}/.exec(texto);
  if (cuerpo) for (const m of cuerpo[1].matchAll(/return\s+(?:p\.IsCitizen\s*\?\s*(\d+)\s*:\s*(\d+)|lvl == 50 \? (\d+) : (\d+)|(\d+))/g))
    for (const g of m.slice(1)) {
      const id = +g;
      if (g !== undefined && id && !partEmitibles.has(id)) partEmitibles.set(id, 'lo elige ParticleToLevel');
    }
}

const partSinDefinir = [];
for (const [id, quien] of partEmitibles)
  if (!particulas[id]) partSinDefinir.push(`la partícula ${id} no está definida en particles.json y ${quien}`);

const sinDefinir = [];
for (const [id, quien] of emitibles) {
  if (efectos[id] || SIN_DEFINIR_CONOCIDOS.has(id)) continue;
  sinDefinir.push(`el efecto ${id} no está definido en fx.json y ${quien}`);
}

// AURAS del equipo (auras.ini → auras.json). Alcanzables todas: cada una la nombra un objeto del obj.dat
// por su clave `Aura`, y el server manda AuraToChar al equiparlo.
const aurasUsadas = new Set();
for (const o of leerGd('obj.json').OBJ) {
  if (!o || typeof o !== 'object') continue;
  const a = ent(baja(o).aura);
  if (a) aurasUsadas.add(a);
}
for (const [i, a] of Object.entries(leer('auras.json').auras))
  verGrh(a.grh, `aura ${i}`, aurasUsadas.has(+i));

// --- VEREDICTO ----------------------------------------------------------------------------------------
console.log(`check-graficos: ${mirados} referencias miradas, ${laminas.size} láminas en disco`);
console.log(`  efectos que el server puede mandar: ${emitibles.size} `
  + `(${fxDelCodigo.size} desde el código, ${fxDeHechizo.size} desde hechizos, ${fxDeMunicion.size} desde munición)`);
console.log(`  partículas que el server puede mandar: ${partEmitibles.size} de ${Object.keys(particulas).length} definidas`);
if (muertas.length) console.log(`  (${muertas.length} rotas en data que NO usa nadie — están rotas en el original también)`);

// Población de control: un verde sobre cero referencias es el silencio de un guardia que no mira.
if (mirados < 2000) {
  console.error(`FALLO: sólo ${mirados} referencias miradas; el check no está leyendo la data`);
  process.exit(1);
}
// Y las premisas de los dos barridos nuevos: si el que lee el server deja de resolver índices —le cambian
// el nombre a la carpeta, o al emisor— este check se queda verde para siempre sin mirar nada. Que falle
// acusándose a sí mismo y no al juego.
if (fuentesCs.length < 20) {
  console.error(`FALLO: sólo ${fuentesCs.length} archivos .cs leídos del server; revisá la ruta, no el juego`);
  process.exit(1);
}
if (fxDelCodigo.size < 3) {
  console.error(`FALLO: el barrido de CreateFX resolvió sólo ${fxDelCodigo.size} efectos; revisá el patrón, no el juego`);
  process.exit(1);
}
if (partEmitibles.size < 20) {
  console.error(`FALLO: el barrido de partículas resolvió sólo ${partEmitibles.size}; revisá el patrón, no el juego`);
  process.exit(1);
}
if (partSinDefinir.length) {
  console.error(`FALLO: ${partSinDefinir.length} partícula(s) que el server manda y particles.json no define`);
  for (const f of partSinDefinir) console.error('  ' + f);
  process.exit(1);
}
if (sinDefinir.length) {
  console.error(`FALLO: ${sinDefinir.length} efecto(s) que el server manda y fx.json no define`);
  for (const f of sinDefinir) console.error('  ' + f);
  process.exit(1);
}
// Cada gráfico de mapa se revisa una sola vez, incluidos los cuadros de animación.
const deMapas = new Set();
for (const archivo of readdirSync(A).filter(f => /^map\d+\.json$/.test(f))) {
  const mapa = leer(archivo);
  const revisar = idx => {
    if (!idx || deMapas.has(idx)) return;
    deMapas.add(idx);
    verGrh(idx, archivo, true);
  };
  for (const fila of mapa.ground) for (const idx of fila) revisar(idx);
  for (const capa of ['objects', 'decorations', 'roofs', 'objs'])
    for (const [, , idx] of mapa[capa] || []) revisar(idx);
}
console.log(`check-graficos: ${deMapas.size} gráficos distintos en las capas de mapas`);
if (rotas.length) {
  console.error(`FALLO: ${rotas.length} gráfico(s) que un jugador PUEDE ver no están definidos`);
  for (const f of rotas.slice(0, 40)) console.error('  ' + f);
  if (rotas.length > 40) console.error(`  ... y ${rotas.length - 40} más`);
  process.exit(1);
}
// --- El relleno que ninguna hoja usa ----------------------------------------------------------------------
//
// Lo que una hoja pesa en el navegador NO es el `.png`, es la imagen decodificada: ancho × alto × 4. Las hojas
// del original venían rellenadas hasta una potencia de dos y el remasterizado ×4 multiplica ese relleno por
// DIECISÉIS, así que la mitad de la memoria de arte del cliente era margen que no dibuja nadie. Se recortó
// (`tools/hd/recortar.py`, y `build.cjs` ya las emite así), y esto es lo que impide que vuelva: una
// regeneración que se olvide del recorte pone esto rojo en vez de devolverle al cliente un gigabyte.
//
// No se exige recorte exacto: hay hojas que no se pueden recortar —tienen píxeles fuera de la caja del
// atlas— y el margen de un art-píxel es a propósito. Lo que se mide es el TOTAL desperdiciado.
{
  const caja = new Map();                       // hoja -> [ancho, alto] que el atlas usa, en píxeles de la hoja
  // LA ESCALA SE LEE DEL CLIENTE, no se copia: si cambia allá, este chequeo mide lo que el cliente dibuja.
  const HD = Number(/const HD = (\d+);/.exec(readFileSync(join(A, '..', 'index.html'), 'utf8'))?.[1] ?? NaN);
  if (!(HD > 0)) throw new Error('check-graficos: no se encontró `const HD` en index.html');
  for (const k of Object.keys(grh)) {
    const g = grh[k];
    if (!g || g.file == null) continue;
    const c = caja.get(g.file) || [0, 0];
    caja.set(g.file, [Math.max(c[0], (g.x + g.w) * HD), Math.max(c[1], (g.y + g.h) * HD)]);
  }
  let total = 0, sobra = 0;
  const peores = [];
  for (const [f, [cw, ch]] of caja) {
    const p = join(A, 'graficos', `${f}.png`);
    if (!laminas.has(`${f}.png`)) continue;
    const [w, h] = tamano(p);
    const usados = Math.min(w, cw + HD) * Math.min(h, ch + HD) * 4;
    total += w * h * 4;
    sobra += w * h * 4 - usados;
    if (w * h * 4 - usados > 8 * 1024 * 1024) peores.push(`${f}.png ${w}x${h}, el atlas llega a ${cw}x${ch}`);
  }
  const porciento = 100 * sobra / total;
  console.log(`check-graficos: las hojas pesan ${(total / 2 ** 30).toFixed(2)} GB decodificadas, ` +
              `${porciento.toFixed(1)} % de relleno sin usar`);
  if (porciento > 15) {
    console.error(`FALLO: ${porciento.toFixed(1)} % de la memoria de arte es margen que no dibuja nadie ` +
                  `(${(sobra / 2 ** 30).toFixed(2)} GB). Corré tools/hd/recortar.py`);
    for (const x of peores.slice(0, 10)) console.error('  ' + x);
    process.exit(1);
  }
}
// LOS GRÁFICOS MODERNOS (Opciones → Video → Gráficos). El cliente recorta cada hoja moderna con la escala que dice
// `graficos-modernos/indice.json`, así que esa escala tiene que ser EXACTAMENTE la relación entre la hoja moderna y la
// clásica: si no, cada sprite sale corrido o cortado. `tools/hd/modernos.mjs` lo controla al instalar, pero un índice
// editado a mano o un png reemplazado después no pasaban por ningún lado. También se mira el sentido contrario: un png
// moderno que el índice no nombra no se ve nunca.
{
  const dir = join(A, 'graficos-modernos');
  const indice = existsSync(join(dir, 'indice.json')) ? JSON.parse(readFileSync(join(dir, 'indice.json'), 'utf8')) : {};
  const errores = [];
  for (const [n, k] of Object.entries(indice)) {
    const moderna = join(dir, `${n}.png`), clasica = join(A, 'graficos', `${n}.png`);
    if (!Number.isInteger(k) || k < 1) { errores.push(`${n}: escala ${k} en el índice`); continue; }
    if (!existsSync(moderna)) { errores.push(`${n}: está en el índice y no hay ${n}.png moderno`); continue; }
    if (!existsSync(clasica)) { errores.push(`${n}: no hay hoja clásica con ese número`); continue; }
    const [mw, mh] = tamano(moderna), [cw, ch] = tamano(clasica);
    if (mw !== cw * k || mh !== ch * k) errores.push(`${n}: mide ${mw}x${mh}, con escala ${k} tiene que medir ${cw * k}x${ch * k}`);
  }
  const sueltas = existsSync(dir) ? readdirSync(dir).filter((f) => /^\d+\.png$/.test(f) && !(f.slice(0, -4) in indice)) : [];
  // Las variantes de suelo: cada una existe y mide lo mismo que su hoja moderna, que tiene que estar en el índice.
  const variantes = existsSync(join(dir, 'variantes.json')) ? JSON.parse(readFileSync(join(dir, 'variantes.json'), 'utf8')) : {};
  for (const [n, v] of Object.entries(variantes)) {
    if (!(n in indice)) { errores.push(`variantes de ${n}: la hoja no está en el índice moderno`); continue; }
    if (!(v.n > 0) || !(v.bloque > 0)) { errores.push(`variantes de ${n}: ${JSON.stringify(v)}`); continue; }
    const [bw, bh] = tamano(join(dir, `${n}.png`));
    for (let k = 1; k <= v.n; k++) {
      const p = join(dir, `${n}-v${k}.png`);
      if (!existsSync(p)) { errores.push(`variantes de ${n}: falta ${n}-v${k}.png`); continue; }
      const [w, h] = tamano(p);
      if (w !== bw || h !== bh) errores.push(`${n}-v${k}.png: mide ${w}x${h} y la hoja mide ${bw}x${bh}`);
    }
  }
  // Y al revés: una variante que `variantes.json` no cuenta viaja en el paquete sin dibujarse nunca.
  for (const f of existsSync(dir) ? readdirSync(dir) : []) {
    const m = /^(\d+)-v(\d+)\.png$/.exec(f);
    if (m && !(variantes[m[1]] && Number(m[2]) <= variantes[m[1]].n)) errores.push(`${f}: variante que variantes.json no cuenta`);
  }
  for (const f of sueltas) errores.push(`${f}: hay un png moderno que el índice no nombra`);
  if (errores.length) {
    console.error(`FALLO: ${errores.length} problema(s) en los gráficos modernos:`);
    for (const e of errores.slice(0, 20)) console.error('  ' + e);
    process.exit(1);
  }
  console.log(`check-graficos: ${Object.keys(indice).length} hojas modernas, cada una a la escala que dice su índice`);
}
console.log('OK: todo lo que un jugador puede ver está definido y tiene su lámina');
