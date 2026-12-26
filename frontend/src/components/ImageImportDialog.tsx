import { useEffect, useRef, useState } from 'react'
import {
  importImages,
  type ImageImportProgress,
  type ZoneDto,
} from '../services/api'

type ImageImportDialogProps = {
  operationId: number
  zones: ZoneDto[]
  onClose: () => void
}

function getError(error: unknown): string {
  if (error instanceof TypeError) {
    return 'Não foi possível conectar à API. Verifique se ela está em execução.'
  }
  return error instanceof Error ? error.message : 'Não foi possível importar os arquivos.'
}

function ImageImportDialog({
  operationId,
  zones,
  onClose,
}: ImageImportDialogProps) {
  const [directoryPath, setDirectoryPath] = useState('')
  const [zoneId, setZoneId] = useState('')
  const [progress, setProgress] = useState<ImageImportProgress | null>(null)
  const [isImporting, setIsImporting] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [wasCancelled, setWasCancelled] = useState(false)
  const abortController = useRef<AbortController | null>(null)

  useEffect(() => () => abortController.current?.abort(), [])

  async function submit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setError(null)
    setWasCancelled(false)
    setProgress(null)
    setIsImporting(true)
    const controller = new AbortController()
    abortController.current = controller

    try {
      await importImages(
        operationId,
        {
          directoryPath: directoryPath.trim(),
          zoneId: zoneId ? Number(zoneId) : null,
        },
        setProgress,
        controller.signal,
      )
    } catch (importError: unknown) {
      if (controller.signal.aborted) {
        setWasCancelled(true)
      } else {
        setError(getError(importError))
      }
    } finally {
      abortController.current = null
      setIsImporting(false)
    }
  }

  function cancelImport() {
    if (isImporting) {
      abortController.current?.abort()
    } else {
      onClose()
    }
  }

  const percentage = progress
    ? progress.found === 0
      ? progress.isComplete ? 100 : 0
      : Math.min(100, Math.round((progress.processed / progress.found) * 100))
    : 0

  return (
    <div className="dialog-backdrop">
      <section
        className="dialog-card image-import-dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby="image-import-title"
      >
        <div className="dialog-heading">
          <div>
            <p className="eyebrow">FOTOGRAFIAS</p>
            <h2 id="image-import-title">Importar pasta</h2>
          </div>
          <button
            className="dialog-close"
            onClick={onClose}
            disabled={isImporting}
            aria-label="Fechar"
          >
            ×
          </button>
        </div>

        <p className="dialog-description">
          Os arquivos originais permanecerão na pasta. A API aceita apenas pastas
          dentro das raízes locais autorizadas e importa arquivos diretamente
          nesta pasta, sem percorrer subpastas.
        </p>

        {!progress?.isComplete && (
          <form onSubmit={(event) => void submit(event)}>
            <label className="form-field">
              <span>Caminho da pasta <span className="required-mark">*</span></span>
              <input
                autoFocus
                value={directoryPath}
                onChange={(event) => setDirectoryPath(event.target.value)}
                placeholder="C:/Users/.../Pictures/Drone"
                autoComplete="off"
                spellCheck={false}
                disabled={isImporting}
                required
              />
              <small>
                Por padrão, a pasta Imagens do usuário é autorizada. Outras raízes
                podem ser configuradas na API.
              </small>
            </label>

            <label className="form-field">
              <span>Zona <span className="optional-label">Opcional</span></span>
              <select
                value={zoneId}
                onChange={(event) => setZoneId(event.target.value)}
                disabled={isImporting}
              >
                <option value="">Sem zona</option>
                {zones.map((zone) => (
                  <option value={zone.id} key={zone.id}>{zone.name}</option>
                ))}
              </select>
            </label>

            {error && <p className="dialog-error" role="alert">{error}</p>}
            {wasCancelled && (
              <p className="import-cancelled" role="status">
                Importação interrompida. Registros já confirmados foram mantidos;
                uma nova tentativa não os duplicará.
              </p>
            )}

            {isImporting && (
              <div className="image-import-progress">
                {progress && (
                  <dl className="image-import-live-stats">
                    <div><dt>Encontrados</dt><dd>{progress.found}</dd></div>
                    <div><dt>Importados</dt><dd>{progress.imported}</dd></div>
                    <div><dt>Duplicados</dt><dd>{progress.duplicates}</dd></div>
                    <div><dt>Com erro</dt><dd>{progress.errors}</dd></div>
                  </dl>
                )}
                <div className="progress-label" role="status">
                  <span>
                    {progress?.currentFile
                      ? `Processando ${progress.currentFile}`
                      : 'Verificando a pasta...'}
                  </span>
                  <span>{percentage}%</span>
                </div>
                <progress
                  value={progress?.processed ?? 0}
                  max={Math.max(progress?.found ?? 0, 1)}
                  aria-label="Progresso da importação"
                />
                {progress?.lastError && (
                  <p className="import-last-error">
                    {progress.currentFile}: {progress.lastError}
                  </p>
                )}
              </div>
            )}

            <div className="dialog-actions">
              <button
                type="button"
                className="button button-secondary"
                onClick={cancelImport}
              >
                {isImporting ? 'Interromper importação' : 'Cancelar'}
              </button>
              <button
                type="submit"
                className="button button-primary"
                disabled={isImporting}
              >
                {isImporting ? 'Importando...' : 'Importar fotografias'}
              </button>
            </div>
          </form>
        )}

        {progress?.isComplete && (
          <div className="image-import-summary" role="status">
            <p>Importação concluída.</p>
            <dl>
              <div><dt>Encontrados</dt><dd>{progress.found}</dd></div>
              <div><dt>Importados</dt><dd>{progress.imported}</dd></div>
              <div><dt>Duplicados</dt><dd>{progress.duplicates}</dd></div>
              <div><dt>Com erro</dt><dd>{progress.errors}</dd></div>
            </dl>
            <div className="progress-label">
              <span>Progresso</span><span>{percentage}%</span>
            </div>
            <progress
              value={progress.processed}
              max={Math.max(progress.found, 1)}
              aria-label="Progresso da importação"
            />
            {progress.lastError && (
              <p className="import-last-error">
                {progress.currentFile}: {progress.lastError}
              </p>
            )}
            <div className="dialog-actions">
              <button className="button button-primary" onClick={onClose}>
                Fechar
              </button>
            </div>
          </div>
        )}
      </section>
    </div>
  )
}

export default ImageImportDialog
