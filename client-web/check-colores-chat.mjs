// EL RESALTADO DEL CHAT: el texto va en blanco y sólo lo importante en color (el hechizo, a quién, el daño, lo que
// cayó). Este check toma de index.html el código que pinta (`COLOR_PARTE` … `partesDeConsola`) y lo prueba contra la
// tabla de mensajes y contra los textos EXACTOS que arma el servidor, que se leen de su código fuente.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import { LOCALE_SMG, parseLocaleMsg, partesDelMensaje } from './dist/src/protocol/localeSmg.js';

// Con los saltos de línea normalizados: con `core.autocrlf` el index.html del disco viene en CRLF y las búsquedas de abajo son en LF.
const html = readFileSync(new URL('./index.html', import.meta.url), 'utf8').replace(/\r\n/g, '\n');
const desde = html.indexOf('    const COLOR_PARTE = ');
const fin = html.indexOf('\n    }\n', html.indexOf('    function partesDeConsola(')) + 7;
assert.ok(desde > 0 && fin > desde, 'falta el código del resaltado en index.html');
const ctx = vm.createContext({ COLOR_NIVEL: '#6fc3ec' });
vm.runInContext(html.slice(desde, fin) + '\n;globalThis.r = { COLOR_PARTE, colorDelNumero, pintarPartes, partesDeConsola };', ctx);
// Lo que sale del contexto de vm se pasa por JSON: sus arreglos son de otro mundo y deepStrictEqual no los iguala.
const plano = x => JSON.parse(JSON.stringify(x));
const COLOR_PARTE = plano(ctx.r.COLOR_PARTE);
const pintarPartes = p => plano(ctx.r.pintarPartes(p)), partesDeConsola = (t, f) => plano(ctx.r.partesDeConsola(t, f));
const NARANJA = '#ff9e4a', VERDE = '#6fdc6f', CELESTE = '#6fc3ec', DORADO = '#ffd700', BLANCO = '#ffffff';

// 1) En pedazos, el mensaje dice lo mismo que entero.
const r = { charName: i => 'Pj' + i, spellName: i => 'Hechizo' + i, itemName: i => 'Obj' + i, npcName: i => 'Npc' + i, skillName: i => 'Skill' + i };
let comparados = 0;
for (const id of Object.keys(LOCALE_SMG).map(Number)) {
  for (const args of ['Gallo Salvaje', '^5%Gallo Salvaje%15', '~3%120', '$598%65', '°7%2', '12', '', '=4', '%%']) {
    assert.equal(partesDelMensaje(id, args, r).map(p => p[0]).join(''), parseLocaleMsg(id, args, r), `mensaje ${id} con "${args}"`);
    comparados++;
  }
}

// 2) Cada dato con su color, y la línea sin color propio.
const colores = (id, args) => pintarPartes(partesDelMensaje(id, args, r)).filter(p => p[1]).map(p => [p[0], p[1]]);
assert.deepEqual(colores(497, '^2%Gallo Salvaje%15'), [['Hechizo2', COLOR_PARTE.hechizo], ['Gallo Salvaje', COLOR_PARTE.nombre], ['15', NARANJA]]);
assert.deepEqual(colores(184, 'Gallo Salvaje'), [['Gallo Salvaje', COLOR_PARTE.nombre]]);
assert.deepEqual(colores(140, '16'), [['16', CELESTE]]);
assert.deepEqual(colores(29, '35'), [['35', DORADO]]);
assert.deepEqual(colores(34, '$598%65'), [['Npc598', COLOR_PARTE.nombre], ['65', NARANJA]]);
for (const id of [33, 197, 198, 199]) assert.equal(colores(id, '40')[0][1], VERDE, `mensaje ${id}: lo que se gana va en verde`);
assert.equal(colores(446, 'Espada%3')[1][1], BLANCO, 'la cantidad fabricada no es daño');

// 3) Los mensajes que arma el servidor, con su texto exacto.
const servidor = ['Net/PacketDispatcher.cs', 'Net/NpcSystem.cs', 'Net/ServerMessages.cs']
  .map(f => readFileSync(new URL('../server/src/CoverAO.Server/' + f, import.meta.url), 'utf8')).join('\n');
const consola = [
  ['{npc.Name} dejó caer {d.Amount}x {name}.', 'Gallo Salvaje dejó caer 1x Pollo.', [['Gallo Salvaje', 'nombre'], ['1x Pollo', 'objeto']]],
  ['{npc.Name} dejó caer {nombre}.', 'Lobo dejó caer Poción Roja.', [['Lobo', 'nombre'], ['Poción Roja', 'objeto']]],
  ['¡Has matado a {target.Name}!', '¡Has matado a Merlin!', [['Merlin', 'nombre']]],
  ['¡{attacker.Name} te ha matado!', '¡Merlin te ha matado!', [['Merlin', 'nombre']]],
  ['Has ganado {reward} puntos de experiencia.', 'Has ganado 120 puntos de experiencia.', [['120', CELESTE]]],
  ['Has apuñalado a {victima.Name} por {dano}.', 'Has apuñalado a Merlin por 48.', [['Merlin', 'nombre'], ['48', NARANJA]]],
  ['Te ha apuñalado {p.Name} por {dano}.', 'Te ha apuñalado Merlin por 48.', [['Merlin', 'nombre'], ['48', NARANJA]]],
  ['Le has robado {n} monedas de oro a {victima.Name}', 'Le has robado 120 monedas de oro a Merlin', [['120', DORADO], ['Merlin', 'nombre']]],
  ['{fam.Nombre} te cura {cura} puntos de vida.', 'Fénix te cura 30 puntos de vida.', [['Fénix', 'nombre'], ['30', VERDE]]],
  ['ComienzoDeLaPunalada = "Has apuñalado la criatura por "', 'Has apuñalado la criatura por 48.', [['48', NARANJA]]],
];
for (const [formato, texto, esperado] of consola) {
  assert.ok(servidor.includes(formato), `el servidor ya no manda "${formato}": actualizar CONSOLA_CON_PARTES`);
  const pintado = partesDeConsola(texto, 0);
  assert.ok(pintado, `"${texto}" debería resaltarse`);
  assert.equal(pintado.map(p => p[0]).join(''), texto);
  assert.deepEqual(pintado.filter(p => p[1]).map(p => [p[0], p[1]]),
    esperado.map(([t, c]) => [t, COLOR_PARTE[c] || c]), texto);
}

// 4) Lo que escribe un jugador no se pinta como si fuera del sistema.
assert.equal(partesDeConsola('[Pepe] Juan dejó caer Espada Mágica.', 22), null, 'susurro');
assert.equal(partesDeConsola('[Pepe] Juan te cura 5 puntos de vida.', 24), null, 'chat de amigos');
assert.equal(partesDeConsola('[Pepe] Juan dejó caer Espada Mágica.', 0), null, 'texto entre corchetes de un jugador');

console.log(`check-colores-chat: ${comparados} mensajes en pedazos dicen lo mismo, ${consola.length} del servidor resaltados, el chat de jugadores sin pintar`);
