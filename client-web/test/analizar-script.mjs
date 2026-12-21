import { API } from 'typescript/sync';

// Los controles solo leen el árbol sintáctico local. Al cerrar la API se libera
// la copia del archivo que conserva el compilador y se termina su proceso.
export function analizarScript(nombre, codigo) {
  const api = new API();
  try {
    return api.createSourceFile(nombre, codigo).sourceFile;
  } finally {
    api.close();
  }
}
