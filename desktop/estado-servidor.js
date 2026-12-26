// Una página de error del proxy también contesta HTTP. Sólo los datos del juego confirman disponibilidad.
const NO_DISPONIBLE = 'El servidor está apagado o no disponible. Intentá de nuevo más tarde.';
const DIRECCION_INVALIDA = 'Usá la raíz del servidor, sin subcarpetas. Por ejemplo, localhost:7669 o https://ao.example.org/.';
const versionValida = (v) => typeof v === 'string' && /^\d+\.\d+\.\d+$/.test(v);

// La firma del cliente se verifica desde / y la conexión del juego usa /ws.
// Rechazar la ruta antes de que URL normalice, por ejemplo, /juego/../ a /.
function normalizar(texto) {
  if (typeof texto !== 'string') return null;
  let t = texto.trim();
  if (!/^[a-z][a-z0-9+.-]*:\/\//i.test(t)) t = 'http://' + t;
  if (!/^https?:\/\/[^/\s?#\\@]+\/?$/i.test(t)) return null;
  try { return new URL(t).origin + '/'; } catch { return null; }
}

function nombreValido(n) {
  if (typeof n !== 'string') return null;
  return n.replace(/[\u0000-\u001f\u007f]/g, '').replace(/\s+/g, ' ').trim().slice(0, 40) || null;
}

function esConfigDelJuego(c) {
  return !!c && versionValida(c.version) && Number.isInteger(c.wsPort) && c.wsPort > 0 && c.wsPort <= 65535;
}

async function consultarEstado(direccion, { pedir, leerJson, esperaMs }) {
  const inicio = performance.now();
  for (const ruta of ['api/publico.json', 'coverao-config.json']) {
    try {
      const r = await pedir(new URL(ruta, direccion), {
        cache: 'no-store', redirect: 'manual', signal: AbortSignal.timeout(esperaMs),
      });
      if (!r.ok) { await r.body?.cancel(); continue; }
      const datos = await leerJson(r);
      const publico = ruta === 'api/publico.json';
      const s = datos?.servidor;
      if (publico ? !(s && versionValida(s.version) && Number.isInteger(s.online) && s.online >= 0) : !esConfigDelJuego(datos))
        continue;
      return {
        enLinea: true, ping: Math.round(performance.now() - inicio),
        jugadores: publico ? s.online : null,
        version: publico ? s.version : datos.version,
        nombre: nombreValido(publico ? s.nombre : datos.nombre),
      };
    } catch { /* si la página pública está deshabilitada o no es JSON, se comprueba la configuración */ }
  }
  return { enLinea: false, ping: null, jugadores: null, version: null, nombre: null };
}

function recordarNombre(servidor, estado) {
  const nombre = estado?.enLinea ? nombreValido(estado.nombre) : null;
  // Una caída o una respuesta sin nombre no borra el último nombre confirmado.
  if (!servidor || !nombre || servidor.nombreDelServer === nombre) return false;
  servidor.nombreDelServer = nombre;
  return true;
}

// La lista la mantiene el proyecto. El menú nunca elige la URL de descarga.
async function directorio({ pedir, leerJson, esperaMs }) {
  const r = await pedir('https://raw.githubusercontent.com/Ayrton09/AO-2027/main/servidores.json', {
    cache: 'no-store', redirect: 'error', credentials: 'omit', signal: AbortSignal.timeout(esperaMs),
  });
  if (!r.ok) { await r.body?.cancel(); throw new Error('Directorio no disponible'); }
  const lista = await leerJson(r);
  if (!Array.isArray(lista) || lista.length > 32) throw new Error('Directorio inválido');
  const unicos = new Map();
  for (const entrada of lista) {
    const nombre = nombreValido(entrada?.nombre);
    const dir = entrada?.direccion;
    if (!nombre || typeof dir !== 'string' || dir.length > 300 || /[\s?#\\@]/.test(dir)) continue;
    const direccion = normalizar(dir);
    if (!direccion) continue;
    const u = new URL(direccion);
    // Sólo dominios HTTPS públicos revisados. Las IP y redes privadas se agregan a mano.
    if (u.protocol !== 'https:' || !/^(?:[a-z0-9-]+\.)+[a-z]{2,63}$/.test(u.hostname)
        || /\.(localhost|local|internal|lan|home|test|invalid|example|arpa)$/.test(u.hostname)) continue;
    if (!unicos.has(direccion)) unicos.set(direccion, { direccion, nombreDelServer: nombre });
  }
  if (lista.length && !unicos.size) throw new Error('Sin entradas válidas');
  return [...unicos.values()];
}

module.exports = { NO_DISPONIBLE, DIRECCION_INVALIDA, normalizar, nombreValido, esConfigDelJuego, consultarEstado, recordarNombre, directorio };
