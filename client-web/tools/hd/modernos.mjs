// INSTALA GRÁFICOS MODERNOS: copia las hojas remasterizadas (ya pasadas por `verificar.py` del paquete) a
// `assets/graficos-modernos/` y rehace `indice.json`, que dice qué hojas tienen versión moderna y a qué escala. La escala sale
// del tamaño: la hoja moderna tiene que medir exactamente un múltiplo entero de la clásica (2 = el doble de ancho y de alto).
// La que no cumple se rechaza y no se copia. Las que ya estaban instaladas se conservan.
//
// Uso:  node tools/hd/modernos.mjs <carpeta con N.png remasterizadas, y sus variantes de suelo N-vK.png si las hay>
import { readFileSync, writeFileSync, copyFileSync, readdirSync, existsSync, mkdirSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const A = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'assets');
const CLASICOS = join(A, 'graficos'), MODERNOS = join(A, 'graficos-modernos');
const origen = process.argv[2];
if (!origen || !existsSync(origen)) { console.error('uso: node tools/hd/modernos.mjs <carpeta con las hojas remasterizadas>'); process.exit(1); }
mkdirSync(MODERNOS, { recursive: true });

const tamano = (p) => { const b = readFileSync(p); return { w: b.readUInt32BE(16), h: b.readUInt32BE(20) }; };
const indicePath = join(MODERNOS, 'indice.json');
const indice = existsSync(indicePath) ? JSON.parse(readFileSync(indicePath, 'utf8')) : {};
let puestas = 0, rechazadas = 0;
const archivos = readdirSync(origen);
for (const f of archivos) {
  const m = /^(\d+)\.png$/.exec(f);
  if (!m) continue;
  const n = m[1], clasica = join(CLASICOS, f);
  if (!existsSync(clasica)) { console.log(`${f}: no hay hoja clásica con ese número`); rechazadas++; continue; }
  const c = tamano(clasica), nv = tamano(join(origen, f));
  const k = nv.w / c.w;
  if (!Number.isInteger(k) || k < 1 || nv.h !== c.h * k) {
    console.log(`${f}: mide ${nv.w}x${nv.h}, tiene que ser un múltiplo entero de ${c.w}x${c.h}`); rechazadas++; continue;
  }
  copyFileSync(join(origen, f), join(MODERNOS, f));
  indice[n] = k; puestas++;
}
// LAS VARIANTES DE SUELO (`<N>-v<K>.png`): mismo tamaño que la hoja moderna N. Se anotan en `variantes.json` con cuántas hay
// y el tamaño del bloque (128 píxeles del original salvo que ya diga otro).
const variantesPath = join(MODERNOS, 'variantes.json');
const variantes = existsSync(variantesPath) ? JSON.parse(readFileSync(variantesPath, 'utf8')) : {};
for (const f of archivos) {
  const m = /^(\d+)-v(\d+)\.png$/.exec(f);
  if (!m) continue;
  const [, n, k] = m, base = join(MODERNOS, `${n}.png`);
  if (!existsSync(base)) { console.log(`${f}: no hay hoja moderna ${n}.png para esta variante`); rechazadas++; continue; }
  const b = tamano(base), v = tamano(join(origen, f));
  if (b.w !== v.w || b.h !== v.h) { console.log(`${f}: mide ${v.w}x${v.h} y la hoja ${n} mide ${b.w}x${b.h}`); rechazadas++; continue; }
  copyFileSync(join(origen, f), join(MODERNOS, f));
  variantes[n] = { n: Math.max(Number(k), (variantes[n] && variantes[n].n) || 0), bloque: (variantes[n] && variantes[n].bloque) || 128 };
  puestas++;
}
if (Object.keys(variantes).length) writeFileSync(variantesPath, JSON.stringify(variantes) + '\n');
const ordenado = Object.fromEntries(Object.entries(indice).sort((a, b) => Number(a[0]) - Number(b[0])));
writeFileSync(indicePath, JSON.stringify(ordenado) + '\n');
console.log(`gráficos modernos: ${puestas} puestas, ${rechazadas} rechazadas, ${Object.keys(ordenado).length} en el índice`);
process.exit(rechazadas ? 1 : 0);
