// El servidor usa este archivo firmado cuando falta data/updates.txt en el volumen del host.
const fs = require('node:fs');
const path = require('node:path');
const { novedadesDelChangelog } = require('../desktop/actualizacion');

const [changelog, carpeta] = process.argv.slice(2);
const lineas = novedadesDelChangelog(fs.readFileSync(changelog, 'utf8'));
if (!lineas.length) throw new Error('Faltan las novedades del paquete en CHANGELOG.md.');
const UPDATE = Object.fromEntries(lineas.map((linea, i) => ['Line' + (i + 1), linea]));
const meta = { INIT: { NumLines: String(lineas.length) }, UPDATE };
fs.writeFileSync(path.join(carpeta, 'gamedata', 'ACTUALIZACIONES.json'), JSON.stringify({ meta }, null, 2));
