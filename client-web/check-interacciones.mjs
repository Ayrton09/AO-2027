// Regresiones del cliente real: bootstrap del libro, atajos, cancelación y muerte.
// Se ejecutan sus funciones y listeners con el codec real y un DOM mínimo; no se copia la lógica.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import * as ts from 'typescript/ast/is';
import { analizarScript } from './test/analizar-script.mjs';
import { ByteQueueWriter, xorBuffer } from './dist/src/codec/bytequeue.js';
import { parseLocaleMsg, partesDelMensaje } from './dist/src/protocol/localeSmg.js';

const html = readFileSync(process.argv[2] || new URL('./index.html', import.meta.url), 'utf8');
const script = html.match(/<script type="module">([\s\S]*?)<\/script>/)[1];
const ast = analizarScript('index.js', script);
const functions = new Map(ast.statements.filter(ts.isFunctionDeclaration).map(n => [n.name.text, n.getText(ast)]));
function declaration(name) {
  for (const s of ast.statements.filter(ts.isVariableStatement))
    for (const d of s.declarationList.declarations)
      if (d.name.getText(ast) === name) return d.initializer.getText(ast);
  throw new Error(`Falta la declaración ${name}`);
}
function listener(target, event) {
  const call = ast.statements.filter(ts.isExpressionStatement).map(n => n.expression).find(n =>
    ts.isCallExpression(n) && n.expression.getText(ast) === target && n.arguments[0]?.text === event);
  assert.ok(call, `Falta ${target}(${event})`);
  return call.arguments[1].getText(ast);
}
function element() {
  let children = [];
  return {
    dataset: {}, style: {}, disabled: false, hidden: true, textContent: '',
    classList: {
      values: new Set(), add(c) { this.values.add(c); }, contains(c) { return this.values.has(c); },
      toggle(c, activo) { if (activo) this.values.add(c); else this.values.delete(c); },
    },
    set innerHTML(v) { children = []; }, get children() { return children; },
    appendChild(c) { children.push(c); },
  };
}
const nodes = new Map();
const $ = id => { if (!nodes.has(id)) nodes.set(id, element()); return nodes.get(id); };
const sent = [], messages = [];
const ctx = vm.createContext({
  $, document: { createElement: element, activeElement: null, body: element(), querySelector: () => null }, ByteQueueWriter, xorBuffer,
  ws: { readyState: 1, send: bytes => sent.push([...bytes]) }, myKey: 0,
  send: writer => ctx.enviarAlJuego(writer.toBytes()), W: () => new ByteQueueWriter(),
  spells: {}, inventory: {}, hotbar: [], spellListEl: $('spelllist'), invgridEl: $('invgrid'),
  dpr: 1, items: null, slotSel: 0, bankOpen: false, fichaDeObjeto: () => '',
  esc: s => s, spellName: id => `Conjuro ${id}`,
  log: text => messages.push(text), buildHotbar() {},
  canvas: $('view'), loggedIn: true, capturandoTecla: null, chatbox: $('chatbox'), modalEl: $('modal'),
  modalCard: { querySelector: selector => $(selector.slice(1)) }, modalKind: null,
  parseLocaleMsg, partesDelMensaje, pintarPartes: partes => partes, partesDeConsola: () => null,
  spellSelfText: () => '', itemName: id => `Objeto ${id}`, npcsIdx: null, SKILL_NAMES: [],
  FUENTES: {}, PISTAS_DE_RECHAZO: {}, spellWords: { 1: 'Dardo' },
  crearGrupo: id => ({ id }),
  accionDe: key => key === 'f' ? 'lanzar' : null, HEADINGS: {},
  closeModal() { $('modal').classList.values.delete('on'); },
  tileDelEvento: () => ({ x: 30, y: 40 }), describirObjetoDelPiso() {},
  chars: new Map([[1, { name: 'Aprendiz', body: 1 }], [2, { name: 'Otra', body: 1 }]]), myCharIndex: 1,
  recentPackets: [], statusEl: $('status'), descansando: false, paralizado: false, montando: false,
  navegando: false, estupido: false, laborando: false, enCombate: false, correoPendiente: false, volverAlHogar: false,
  ground: new Map(), sueloOrdenado: new WeakMap(), objParticulas: { 63: 104 },
  emisoresDeObjetos: [], emisoresDeObjetosSello: '',
  sheets: {}, loading: {}, failedSheets: new Set(), _marcaDeMapa: 0, graficos: 'modernos',
  indiceModerno: { 6000: 3 }, pedirHoja: (n, escala) => { ctx.pedido = [n, escala]; },
  espectador: null, currentMap: 1, map: { name: 'Ullathorpe' },
  fetch: async () => ({ ok: false }), urlDelMapa: (n) => `./assets/map${n}.json`, myStats: null, myAttrs: null, myFood: { cur: 100, max: 100 }, myThirst: { cur: 100, max: 100 },
  coordsEl: $('coords'), perfEl: $('perf'), latenciaMs: null, fpsAvg: 0, style: {},
  fillEl: Object.fromEntries(['hp', 'mana', 'ener', 'food', 'thirst'].map(k => [k, $('f-' + k)])),
  valEl: Object.fromEntries(['hp', 'mana', 'ener', 'food', 'thirst'].map(k => [k, $('v-' + k)])),
  esc_: (el, k, val) => { if (k === 't') el.textContent = String(val); else if (k === 'w') el.style.width = val; },
  soltarTeclas() {}, abrirChat() {}, resolverPersonaje: (name, status) => ({ name, status }),
  dying: new Map(), podarLoViejo() {},
});
const run = code => vm.runInContext(code, ctx);
run(`const CLIENT = ${declaration('CLIENT')}; let selectedSpell = ${declaration('selectedSpell')};
  let workSkill = 0, comercioAviso = '', slotDescripcion = 0, _goldCache = null, _coordsCache = null, _perfCache = null;
  const TOPE_DE_HOJAS = ${declaration('TOPE_DE_HOJAS')}, MAPAS_DE_GRACIA = ${declaration('MAPAS_DE_GRACIA')};
  const COLOR_PALABRAS = ${declaration('COLOR_PALABRAS')}, SUBIDA_DEL_PERSONAJE = ${declaration('SUBIDA_DEL_PERSONAJE')};
  const SKILL_MAGIA_CLIENTE = 8, SKILL_PROYECTILES = 6;
  const CUERPO_MUERTO = ${declaration('CUERPO_MUERTO')};
  const ATRIB_TOPE = ${declaration('ATRIB_TOPE')}, hudEl = ${declaration('hudEl')},
        _expCache = ${declaration('_expCache')}, valoresDeBarra = ${declaration('valoresDeBarra')},
        ranurasVacias = ${declaration('ranurasVacias')};`);
for (const name of ['buildSpellList', 'lanzarHechizo', 'fireHotbar', 'modoPunteria', 'salirDePunteria', 'apply', 'pintarEstados', 'estoyMuerto', 'avisarEnComercio', 'buildInv', 'pintarDescripcionItem', 'inventarioVisible', 'syncStats', 'setBar',
  'enviarAlJuego', 'aplicarEscenaEspectador', 'aplicarPanelEspectador', 'cerrarVistaEspectador', 'aparienciaPersonaje', 'pedirFinDeEspectador', 'mostrarControlesEspectador',
  'navegarEspectador', 'personajeEn', 'enAmbasVistas', 'cambioElMapaVisible', 'soltarHojasQueNadieUsa',
  'memoriaDeLasHojas', 'loadSheet', 'limpiarSuelo', 'cambioElSuelo', 'particulasDelSuelo', 'quitarGrupo'])
  if (functions.has(name)) run(functions.get(name));
run(`const keydown = ${listener('addEventListener', 'keydown')};
  const worldClick = ${listener('canvas.addEventListener', 'click')};
  const castClick = ${listener("$('btn-cast').addEventListener", 'click')};
  const anteriorEspectador = ${listener("$('espectador-anterior').addEventListener", 'click')};
  const siguienteEspectador = ${listener("$('espectador-siguiente').addEventListener", 'click')};
  const inventoryHover = ${listener('invgridEl.addEventListener', 'mouseover')};`);
const selected = () => $('spelllist').children.filter(n => n.classList.contains('sel')).map(n => n.dataset.slot);
const packet = (slot, spell) => run(`apply({name:'ChangeSpellSlot',fields:{slot:${slot},spell:${spell}}})`);
const key = value => { ctx.event = { key: value, preventDefault() {} }; run('keydown(event)'); };

// El adjunto permanece visible mientras se espera al servidor y también si éste rechaza el retiro.
{
  const box = { innerHTML: '' };
  const botones = [element(), element()];
  let abierto = false;
  ctx.openPanel = (_titulo, html) => {
    assert.match(html, /class="subpane on" data-p="correo"/);
    abierto = true;
    box.innerHTML = '';
    return { addEventListener() {} };
  };
  ctx.modalCard.querySelectorAll = () => [];
  ctx.document.getElementById = id => id === 'mail-box' ? (abierto ? box : null) : $(id);
  ctx.document.querySelectorAll = selector => selector === '#mail-box button' ? botones : [];
  run(`let cartas = [], esperandoBandeja = false; ${functions.get('renderCartas')} ${functions.get('operarCarta')}`);
  run(`const WORK_SKILLS = [], SKILLS_MOD = []; let puntosLibres = 0; ${functions.get('openActions')}`);
  const recibir = (id) => run(`apply({name:'CorreoList',fields:{cartas:[{objIndex:${id}, cantidad:2, carta:'Hola', emisor:'Ana'}]}})`);
  recibir(38);
  assert.equal(box.innerHTML, '');
  run("apply({name:'AbrirFormularios',fields:{form:6}})");
  assert.match(box.innerHTML, /Retirar 2x #38/);
  assert.match(box.innerHTML, /disabled title="Retirá el adjunto/);
  run('operarCarta(1, false); operarCarta(1, true); operarCarta(1, true)');
  assert.deepEqual(sent.splice(0), [[96, 5, 1]]);
  botones.forEach(b => { b.disabled = false; });
  run("openActions('correo')");
  assert.ok(botones.every(b => b.disabled));
  assert.match(box.innerHTML, /Retirar 2x #38/);
  recibir(38);
  run('operarCarta(1, false); operarCarta(1, true)');
  assert.deepEqual(sent.splice(0), [[96, 5, 1]]);
  recibir(0);
  assert.doesNotMatch(box.innerHTML, /mail-take/);
  run('operarCarta(1, false); operarCarta(1, false)');
  assert.deepEqual(sent.splice(0), [[96, 6, 1]]);
  run("apply({name:'CorreoList',fields:{cartas:[]}})");
  assert.match(box.innerHTML, /No tenés cartas/);
  delete ctx.openPanel;
  delete ctx.modalCard.querySelectorAll;
  delete ctx.document.getElementById;
  delete ctx.document.querySelectorAll;
}

packet(1, 6); // El mago recién creado sólo conoce el conjuro de la primera ranura.
assert.deepEqual(selected(), [1], 'El primer conjuro debe quedar seleccionado al entrar');
run('castClick()');
assert.deepEqual(sent.pop(), [run('CLIENT.CastSpell'), 1]);
key('f');
assert.deepEqual(sent.pop(), [run('CLIENT.CastSpell'), 1], 'F y Lanzar deben usar la misma selección');
packet(3, 3);
ctx.hotbar.push({kind: 'spell', id: 3});
run('fireHotbar(0)');
assert.deepEqual(sent.pop(), [run('CLIENT.CastSpell'), 3]);
assert.deepEqual(selected(), [3], 'La lista debe mostrar el conjuro elegido por la hotbar');
packet(3, 0);
assert.deepEqual(selected(), [1], 'Si desaparece la ranura elegida debe quedar un conjuro válido');
packet(1, 0);
assert.equal($('btn-cast').disabled, true);
const before = sent.length;
key('f'); run('castClick()');
assert.equal(sent.length, before, 'Un libro vacío no debe enviar CastSpell de una ranura inexistente');

for (const skill of [8, 6, 20]) {
  run(`modoPunteria(${skill})`);
  key('Escape');
  assert.equal($('view').style.cursor, '');
  const start = sent.length;
  run('worldClick({})');
  assert.deepEqual(sent.slice(start).map(p => p[0]), [run('CLIENT.LeftClick'), run('CLIENT.DoubleClick')],
    'Después de Escape el clic debe interactuar, sin lanzar ni trabajar');
}
// Escape en un formulario conserva la prioridad del formulario.
run('modoPunteria(8)'); $('modal').classList.add('on'); key('Escape');
assert.equal($('modal').classList.contains('on'), false);
assert.equal(run('workSkill'), 8);
key('Escape'); assert.equal(run('workSkill'), 0);

run('modoPunteria(8)');
run('apply({name:"CharacterChange",fields:{charIndex:2,body:CUERPO_MUERTO}})');
assert.equal(run('workSkill'), 8, 'La muerte ajena no cancela mi apuntado');
run('apply({name:"CharacterChange",fields:{charIndex:1,body:CUERPO_MUERTO}})');
assert.equal(run('workSkill'), 0);
assert.equal($('ayuda-muerte').hidden, false);
assert.match($('status').textContent, /muerto/);
const logs = messages.length;
run('apply({name:"CharacterChange",fields:{charIndex:1,body:21}})');
assert.equal($('ayuda-muerte').hidden, true);
assert.doesNotMatch($('status').textContent, /muerto/);
assert.equal(messages.length, logs + 1);
assert.match(messages.at(-1), /ropa.*energía/);
run('apply({name:"CharacterChange",fields:{charIndex:1,body:1}})');
assert.equal(messages.length, logs + 1, 'Cambiar equipo estando vivo no repite el aviso de resurrección');
ctx.modalKind = 'commerce';
for (const [id, text] of [[26, 'Oro insuficiente.'], [148, 'El NPC no esta interesado en comprar ese objeto.'], [25, 'No podés tener mas objetos.']]) {
  run(`apply({name:'LocaleMsg',fields:{msgId:${id},args:'',mode:0,font:0}})`);
  assert.equal($('comercio-aviso').hidden, false);
  assert.equal($('comercio-aviso').textContent, text, 'El rechazo debe ser visible en la tienda, además del chat');
}
const aviso = $('comercio-aviso').textContent;
run("apply({name:'LocaleMsg',fields:{msgId:1,args:'10',mode:2,font:2}})");
assert.equal($('comercio-aviso').textContent, aviso, 'El daño de combate no debe tapar el rechazo de la compra');
run("avisarEnComercio('')");
assert.equal($('comercio-aviso').hidden, true);
ctx.modalKind = 'bank';
run("apply({name:'LocaleMsg',fields:{msgId:26,args:'',mode:0,font:0}})");
assert.equal($('comercio-aviso').hidden, true, 'Un mensaje posterior no debe reabrir una tienda cerrada');
ctx.modalKind = null;
run("apply({name:'ChangeInventorySlot',fields:{slot:4,objIndex:563,amount:1,equipped:true}})");
ctx.hover = { target: { closest: () => ({ dataset: { slot: 4 } }) } };
run('inventoryHover(hover)');
assert.match($('itemdesc').textContent, /equipado/);
run("apply({name:'ChangeInventorySlotUser',fields:{slot:4,accion:2}})");
assert.doesNotMatch($('itemdesc').textContent, /equipado/, 'Desequipar al morir debe refrescar la ficha sin mover el mouse');
run("apply({name:'ChangeInventorySlot',fields:{slot:4,objIndex:461,amount:2,equipped:false}})");
assert.equal($('itemdesc').textContent, 'Objeto 461 (x2)', 'La ficha debe seguir el objeto actual de la ranura');
run("apply({name:'ChangeInventorySlotUser',fields:{slot:4,accion:3,valor:1}})");
assert.equal($('itemdesc').textContent, 'Objeto 461');
run("apply({name:'ChangeInventorySlotUser',fields:{slot:4,accion:3,valor:0}})");
assert.equal($('itemdesc').textContent, '—', 'Consumir o quitar el último objeto no deja una ficha vieja');
run(`apply({name:'UpdateUserStats',fields:{minHp:49,maxHp:50,gold:99,level:10}});
  apply({name:'ChangeInventorySlot',fields:{slot:4,objIndex:461,amount:2,equipped:false}});
  apply({name:'ChangeSpellSlot',fields:{slot:1,spell:6}});
  syncStats();`);
assert.equal($('v-hp').textContent, '49/50');

// La cantidad de objetos puede no cambiar entre dos cuadros aunque cambien los emisores.
const llamas = () => JSON.parse(run('JSON.stringify(particulasDelSuelo())'));
run("apply({name:'ObjectCreate',fields:{x:42,y:45,objIndex:63,amount:1}})");
assert.deepEqual(llamas(), [[42, 45, 104]]);
run(`apply({name:'ObjectDelete',fields:{x:42,y:45}});
  apply({name:'ObjectCreate',fields:{x:49,y:49,objIndex:63,amount:1}});`);
assert.deepEqual(llamas(), [[49, 49, 104]]);
run("apply({name:'ObjectCreate',fields:{x:49,y:49,objIndex:1,amount:1}})");
assert.deepEqual(llamas(), []);
run("limpiarSuelo(); apply({name:'ObjectCreate',fields:{x:1,y:2,objIndex:63,amount:1}})");
assert.deepEqual(llamas(), [[1, 2, 104]]);
run('limpiarSuelo()');
assert.deepEqual(llamas(), []);

run('sheets[6000] = {_uso:0,_bytes:TOPE_DE_HOJAS}; sheets[6001] = {_uso:0,_bytes:1024}');
run(`apply({name:'EscenaEspectador',fields:{
  objetivo:2,mapa:1,nombre:'Otra',personajes:[{charIndex:2,x:50,y:50,body:1}],suelo:[]
}})`);
assert.equal($('aviso-espectador').hidden, false);
assert.equal($('nombre-espectado').textContent, 'Observando a Otra · Mapa 1');
assert.equal($('view').inert, true);
assert.equal(run('espectador.personajes.get(2).x'), 50);
assert.equal(run('chars.get(2).x'), undefined, 'La cámara y el mundo propio tienen estados separados');
run(`apply({name:'CreateFX',fields:{charIndex:2,fx:5,fxLoops:0}});
  apply({name:'EscenaEspectador',fields:{
    objetivo:2,mapa:1,nombre:'Otra',personajes:[{charIndex:2,x:50,y:50,body:1}],suelo:[]
  }});`);
assert.equal(run('espectador.personajes.get(2).fxIndex'), 5, 'La vista observada conserva el efecto al renovar la escena');
assert.equal(run('chars.get(2).fxIndex'), 5, 'El mundo propio conserva el mismo efecto');
assert.equal(ctx._marcaDeMapa, 0, 'Observar en el mismo mapa no envejece las hojas');
run(`chars.get(2).particulas = [{ id: 3 }];
  apply({name:'EfectoCharParticula',fields:{charIndex:2,particle:3,time:10}});
  apply({name:'ChatOverHeadLocale',fields:{charIndex:2,modo:1,index:1}});
  apply({name:'AuraToChar',fields:{charIndex:2,tipo:1,aura:3}});`);
for (const c of [ctx.chars.get(2), ctx.espectador.personajes.get(2)]) {
  assert.equal(c.chatText, 'Dardo');
  assert.equal(c.auras[1], 3);
  assert.equal(c.particulas.length, 1);
  assert.equal(c.particulas[0].id, 3);
}
run(`apply({name:'EfectoCharParticula',fields:{charIndex:2,particle:3,remove:true}});
  apply({name:'RemoveCharDialog',fields:{charIndex:2}});`);
for (const c of [ctx.chars.get(2), ctx.espectador.personajes.get(2)]) {
  assert.equal(c.chatAt, 0);
  assert.ok(c.particulas[0].destruir);
}
run('syncStats()');
assert.equal($('v-hp').textContent, '—', 'Durante el cambio de vista no deben verse los datos del GM');
assert.equal($('invgrid').children[3].dataset.obj, undefined);
run(`const panelOtra = {objetivo:2,stats:{minHp:35,maxHp:80,level:22,gold:500},
  attrs:{fuerza:20,agilidad:18},food:{cur:12,max:100},thirst:{cur:30,max:90},
  inventory:{4:{objIndex:563,amount:1,equipped:true}},spells:{3:18}};
  apply({name:'PanelEspectador',fields:panelOtra}); syncStats();`);
assert.equal($('v-hp').textContent, '35/80');
assert.equal($('levelnum').textContent, '22');
assert.equal($('v-thirst').textContent, '30/90');
assert.equal($('invgrid').children[3].dataset.obj, 563);
assert.equal($('invgrid').children[3].draggable, false);
assert.equal($('spelllist').children[0].textContent, 'Conjuro 18');
assert.equal($('btn-cast').disabled, true);
run(`apply({name:'UpdateHP',fields:{minHp:27}});
  apply({name:'ChangeInventorySlot',fields:{slot:4,objIndex:777,amount:1,equipped:false}});
  apply({name:'EscenaEspectador',fields:{objetivo:2,mapa:2,nombre:'Otra',personajes:[],suelo:[]}});
  syncStats();`);
assert.equal(ctx._marcaDeMapa, 1);
assert.ok(ctx.sheets[6000], 'Se respeta la gracia de dos mapas');
ctx.sheets[6001]._uso = 1;
assert.equal($('v-hp').textContent, '35/80', 'El viaje del mismo objetivo conserva su ficha');
assert.equal($('invgrid').children[3].dataset.obj, 563, 'Cambiar la mochila del GM no cambia la observada');
const antesDeEspectar = sent.length;
key('f'); run('worldClick({}); castClick()');
assert.equal(sent.length, antesDeEspectar, 'La observación bloquea las acciones de teclado y de ratón');
run('anteriorEspectador(); siguienteEspectador();');
assert.deepEqual(sent.slice(-2), [[run('CLIENT.NavegarEspectador'), 0], [run('CLIENT.NavegarEspectador'), 1]]);
key('Escape');
assert.deepEqual(sent.at(-1), [run('CLIENT.GMCommands'), 242]);
run(`apply({name:'EscenaEspectador',fields:{objetivo:3,mapa:1,nombre:'Tropero',personajes:[],suelo:[]}});
  apply({name:'PanelEspectador',fields:panelOtra}); syncStats();`);
assert.equal(ctx._marcaDeMapa, 2);
assert.equal(ctx.sheets[6000], undefined, 'Al navegar se libera la hoja vieja si se superó el presupuesto');
assert.ok(ctx.sheets[6001]);
run('loadSheet(6000)');
assert.deepEqual(ctx.pedido, [6000, 3], 'Una hoja descartada se vuelve a pedir a su escala');
assert.equal($('v-hp').textContent, '—', 'Un panel de otro objetivo no debe aparecer al navegar');
assert.equal($('invgrid').children[3].dataset.obj, undefined);
run("apply({name:'EscenaEspectador',fields:{objetivo:0}})");
assert.equal($('aviso-espectador').hidden, true);
assert.equal($('view').inert, false);
run('syncStats()');
assert.equal($('v-hp').textContent, '27/50');
assert.equal($('invgrid').children[3].dataset.obj, 777);
assert.deepEqual(selected(), [1]);
const fueraDeLaVista = sent.length;
run('siguienteEspectador()');
assert.equal(sent.length, fueraDeLaVista);
run('worldClick({})');
assert.equal(sent.at(-1)[0], run('CLIENT.DoubleClick'));

// Lo de un instante que el server le reenvía al que observa: el hechizo y el fantasma del observado, no del mundo propio.
run(`apply({name:'EscenaEspectador',fields:{objetivo:5,mapa:3,nombre:'Bot',personajes:[{charIndex:5,x:20,y:20,body:1},{charIndex:6,x:21,y:20,body:1}],suelo:[]}});
  apply({name:'CreateFX',fields:{charIndex:5,fx:7,fxLoops:0}});`);
assert.ok(run('espectador.personajes.get(5).fxAt') > 0, 'El hechizo sobre el observado se ve');
run("apply({name:'EscenaEspectador',fields:{objetivo:5,mapa:3,nombre:'Bot',personajes:[{charIndex:5,x:20,y:20,body:1},{charIndex:6,x:21,y:20,body:1}],suelo:[]}})");
assert.equal(run('espectador.personajes.get(5).fxIndex'), 7, 'La foto siguiente no corta el hechizo en curso');
run("apply({name:'CharacterRemove',fields:{charIndex:6,faded:true}})");
assert.equal(run('espectador.personajes.has(6)'), false);
assert.equal(run('dying.get(6).mapaDelFantasma'), 3, 'El que muere al lado del observado deja su fantasma en ese mapa');
const pasos = [];
ctx.moverA = (c, x, y) => { c.x = x; c.y = y; };
ctx.sonarPaso = (_c, x, y) => pasos.push([x, y]);
run(`chars.set(7, {x:10, y:10, body:1});
  apply({name:'CharacterMove',fields:{charIndex:7,x:11,y:10}});
  apply({name:'CharacterRemove',fields:{charIndex:2,faded:true}});`);
assert.equal(ctx.chars.get(7).x, 11, 'El mundo del GM conserva los movimientos mientras observa');
assert.deepEqual(pasos, [], 'Los pasos del mapa del GM no suenan en el del observado');
assert.equal(ctx.chars.has(2), false, 'El que se fue del mundo del GM no reaparece al volver');
assert.equal(ctx.dying.get(2).mapaDelFantasma, ctx.currentMap, 'El fantasma del mundo propio queda en su mapa');
run("apply({name:'EscenaEspectador',fields:{objetivo:0}})");
run("apply({name:'CharacterMove',fields:{charIndex:7,x:12,y:10}})");
assert.deepEqual(pasos, [[12, 10]], 'Al dejar la cámara se oyen los pasos del mundo propio');

assert.equal(ctx._marcaDeMapa, 4, 'Ir a otro mapa y volver al propio suma dos cambios');

// Un margen transparente fuera de la hoja no debe estirar la parte visible ni moverla.
run(`const HD = ${declaration('HD')}, escalaDe = ${declaration('escalaDe')};
  function pedirDibujo() {} function scheduleIconRefresh() {}`);
for (const name of ['guardarHoja', 'dGrh']) run(functions.get(name));
const atlas = JSON.parse(readFileSync(new URL('./assets/grh.json', import.meta.url))).grh;
const escalas = JSON.parse(readFileSync(new URL('./assets/graficos-modernos/indice.json', import.meta.url)));
// La Sierpe y el Demonio intercalaban cuadros sin un solo píxel visible en ambas escalas.
for (const [animacion, vacios] of [[5698, [5679, 5680, 5681]], [5699, [5685, 5686, 5687]],
  [5700, [5691, 5692]], [5701, [5696, 5697]], [22692, [22680]], [22693, [22688]]]) {
  assert.equal(atlas[animacion].frames.length, animacion < 6000 ? 3 : 8);
  assert.ok(atlas[animacion].frames.every(f => !vacios.includes(f)));
}
for (const [id, ancho, alto] of [
  [696, 178, 256], [2215, 32, 31], [21006, 64, 64], [6000, 32, 32],
  [31788, 48, 35], [31793, 48, 35], [31798, 48, 35], [31803, 48, 33],
  [22303, 289, 297], [22304, 289, 297], [22305, 289, 297],
]) {
  const g = atlas[id];
  for (const [dir, k] of [['graficos', 1], ['graficos-modernos', escalas[g.file]]]) {
    const png = readFileSync(new URL(`./assets/${dir}/${g.file}.png`, import.meta.url));
    const hoja = { _hd: k, naturalWidth: png.readUInt32BE(16), naturalHeight: png.readUInt32BE(20) };
    ctx.guardarHoja(g.file, hoja, hoja.naturalWidth * hoja.naturalHeight * 4);
    for (const m of [0, 0.5]) {
      let destino;
      const lienzo = { imageSmoothingEnabled: m > 0, drawImage: (_, ...args) => { destino = args; } };
      ctx.dGrh(lienzo, hoja, g, 12.1, -9.2, g.w * 2, g.h * 2);
      assert.deepEqual(destino, [g.x * k + m, g.y * k + m, ancho * k - 2 * m, alto * k - 2 * m,
        12, -9, ancho * 2, alto * 2], `Recorte ${id} en ${dir}`);
    }
  }
}

// En el perfil que se despegaba, el cuerpo tiene el cuello tres píxeles más abajo que de frente.
const sprite = (h, desde) => ({ w: 8, h, pixeles: Uint8Array.from({ length: 8 * h }, (_, i) => Number(i >= 8 * desde)) });
Object.assign(ctx, { TILE: 32, staticGrh: g => g, silueta: g => g.pixeles, personaje: { body: 248, head: 507 },
  bodies: { 248: { walk: [sprite(46, 8), sprite(46, 11), sprite(46, 8), sprite(46, 8)], head: [0, -38] } },
  headsIdx: { 507: { head: Array.from({ length: 4 }, () => sprite(16, 0)) } },
});
run(`const TOPE_FRONTAL_DEL_CUELLO = ${declaration('TOPE_FRONTAL_DEL_CUELLO')},
  TOPE_DEL_CUELLO = ${declaration('TOPE_DEL_CUELLO')}, cuellos = ${declaration('cuellos')};`);
for (const name of ['medirCuello', 'bajadaDelCuello']) run(functions.get(name));
assert.equal(run('bajadaDelCuello(personaje, bodies[248], 2)'), 3);
assert.equal(run('bajadaDelCuello(personaje, bodies[248], 3)'), 0);
assert.equal(run('bajadaDelCuello(personaje, bodies[248], 4)'), 0);
console.log('check-interacciones: OK — libro, atajos, muerte, comercio, inventario y observación');
