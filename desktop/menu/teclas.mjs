// El menú y el cliente firmado usan las mismas acciones y preferencias ao_teclas.
// generar-version.mjs copia este módulo al dist del cliente al compilar.
export const TECLAS_DEF = Object.freeze({
  combate: 'c', agarrar: 'a', tirar: 't', usar: 'u', equipar: 'e', domar: 'd', robar: 'r',
  seguroRes: 's', ocultarse: 'o', nombres: 'n', actualizar: 'l',
  hechizos: 'h', info: 'i', clan: 'j', meditar: 'm', habilidades: 'k', lanzar: 'f', escalado: 'p',
  inventario: 'b',
});
export const TECLAS_NOMBRE = Object.freeze({
  combate: 'modo combate', agarrar: 'agarrar del piso', tirar: 'tirar el elegido',
  usar: 'usar el elegido', equipar: 'equipar el elegido', domar: 'domar', robar: 'robar',
  seguroRes: 'seguro de resurrección', ocultarse: 'ocultarse', nombres: 'nombres on/off',
  actualizar: 'actualizar posición', hechizos: 'libro de hechizos', info: 'estadísticas',
  clan: 'panel de clan', meditar: 'meditar', habilidades: 'habilidades', lanzar: 'lanzar hechizo',
  escalado: 'escalado del mundo', inventario: 'inventario (interfaz moderna)',
});

// Las flechas, Enter, Escape y las teclas de función quedan reservadas para el juego.
const CON_NOMBRE = new Set(['shift', 'control', 'alt', 'delete', 'end', 'home', 'insert',
  'pageup', 'pagedown', 'tab', ' ', 'backspace']);
const valida = k => typeof k === 'string' && (/^[a-z0-9]$/.test(k) || CON_NOMBRE.has(k));

export function leerTeclas(texto) {
  const teclas = { ...TECLAS_DEF };
  let guardadas;
  try { guardadas = JSON.parse(texto); } catch { return teclas; }
  if (!guardadas || typeof guardadas !== 'object') return teclas;
  // Una reasignación tiene prioridad sobre una tecla de fábrica, incluso en configuraciones
  // viejas que omitían la acción desasignada o anteriores a la incorporación de Inventario.
  const ocupadas = new Set();
  for (const a of Object.keys(teclas)) {
    const k = guardadas[a];
    if (k === '') teclas[a] = '';
    else if (valida(k) && k !== TECLAS_DEF[a]) {
      teclas[a] = ocupadas.has(k) ? '' : k;
      ocupadas.add(k);
    }
  }
  for (const a of Object.keys(teclas))
    if (teclas[a] === TECLAS_DEF[a] && ocupadas.has(teclas[a])) teclas[a] = '';
  return teclas;
}

export function reasignarTecla(teclas, accion, k) {
  if (!Object.hasOwn(TECLAS_DEF, accion) || !valida(k)) return false;
  // El vacío explícito evita que al volver a abrir el juego reaparezca la tecla de fábrica.
  for (const a of Object.keys(teclas)) if (teclas[a] === k) teclas[a] = '';
  teclas[accion] = k;
  return true;
}
