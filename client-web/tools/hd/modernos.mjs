// INSTALA GRÁFICOS MODERNOS: copia las hojas remasterizadas (ya pasadas por `verificar.py` del paquete) a
// `assets/graficos-modernos/` y rehace `indice.json`, que dice qué hojas tienen versión moderna y a qué escala. La escala sale
// del tamaño: la hoja moderna tiene que medir exactamente un múltiplo entero de la clásica (2 = el doble de ancho y de alto).
// La que no cumple se rechaza y no se copia. Las que ya estaban instaladas se conservan.
//
// Uso:  node tools/hd/modernos.mjs <carpeta con N.png remasterizadas>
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
for (const f of readdirSync(origen)) {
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
const ordenado = Object.fromEntries(Object.entries(indice).sort((a, b) => Number(a[0]) - Number(b[0])));
writeFileSync(indicePath, JSON.stringify(ordenado) + '\n');
console.log(`gráficos modernos: ${puestas} puestas, ${rechazadas} rechazadas, ${Object.keys(ordenado).length} en el índice`);
process.exit(rechazadas ? 1 : 0);
