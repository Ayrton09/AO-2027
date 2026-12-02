// El armador toma Electron de node_modules. Un directorio viejo no debe producir otra versión que la fijada.
// LOS OVERRIDES DE package.json (02/12) llevan tar a la 8 para cerrar sus alertas de seguridad. Ojo: en tar 8, `tar.extract()`
// sin `file` devuelve una promesa y no un stream, y node-gyp 12 lo usa como stream para bajar los headers de Electron. Hoy no
// importa porque la app no tiene módulos nativos (no hay `dependencies`) y node-gyp no corre; si algún día se agrega uno, el
// armado se corta acá con este aviso en vez de fallar adentro de node-gyp.
function comprobarDependencias(lock, instalada) {
  for (const nombre of ['electron', 'electron-builder']) {
    const esperada = lock?.packages?.[`node_modules/${nombre}`]?.version;
    if (!esperada || instalada(nombre) !== esperada)
      throw new Error(`Las dependencias de escritorio no coinciden con package-lock.json (${nombre}). Ejecutá npm ci en desktop antes de armar.`);
  }
  const nativas = Object.keys(lock?.packages?.['']?.dependencies ?? {});
  if (nativas.length && lock?.packages?.['node_modules/tar']?.version?.startsWith('8.'))
    throw new Error(`La app ahora tiene dependencias (${nativas.join(', ')}) y tar está en la 8 por los overrides: node-gyp 12 no anda con tar 8. Revisá los overrides de desktop/package.json antes de armar.`);
}
module.exports = { comprobarDependencias };
