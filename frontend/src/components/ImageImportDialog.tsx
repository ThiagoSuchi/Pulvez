import { useEffect, useRef, useState } from 'react'
import {
  importImages,
  isDesktopShell,
  selectDesktopImages,
  type ImageImportProgress,
  type ZoneDto,
  type DesktopImageSelection,
  type ImageImportRequest,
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
  const [desktopSelection, setDesktopSelection] =
    useState<DesktopImageSelection | null>(null)
  const [showAllFileNames, setShowAllFileNames] = useState(false)
  const [zoneId, setZoneId] = useState('')
  const [progress, setProgress] = useState<ImageImportProgress | null>(null)
  const [isImporting, setIsImporting] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [wasCancelled, setWasCancelled] = useState(false)
  const abortController = useRef<AbortController | null>(null)
  const desktopMode = isDesktopShell()

  useEffect(() => () => abortController.current?.abort(), [])

  async function submit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    let request: ImageImportRequest
    if (desktopMode) {
      if (!desktopSelection) {
        setError('Selecione uma pasta ou fotografias antes de iniciar a importação.')
        return
      }
      request = {
        directoryPath: null,
        selectionId: desktopSelection.selectionId,
        zoneId: zoneId ? Number(zoneId) : null,
      }
    } else {
      request = {
        directoryPath: directoryPath.trim(),
        zoneId: zoneId ? Number(zoneId) : null,
      }
    }
    setError(null)
    setWasCancelled(false)
    setProgress(null)
    setIsImporting(true)
    if (desktopMode) {
      setDesktopSelection(null)
    }
    const controller = new AbortController()
    abortController.current = controller

    try {
      await importImages(
        operationId,
        request,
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

  async function selectImages(kind: 'folder' | 'files') {
    setError(null)
    try {
      const selection = await selectDesktopImages(kind)
      if (selection) {
        setDesktopSelection(selection)
        setShowAllFileNames(false)
      }
    } catch (selectionError: unknown) {
      setError(getError(selectionError))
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
            <h2 id="image-import-title">Importar fotografias</h2>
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
          Os arquivos originais permanecerão no local. A importação não percorre
          subpastas e não envia fotografias para serviços externos.
        </p>

        {!progress?.isComplete && (
          <form onSubmit={(event) => void submit(event)}>
            {desktopMode ? (
              <div className="form-field">
                <span>Origem das fotografias <span className="required-mark">*</span></span>
                <div className="dialog-actions">
                  <button
                    type="button"
                    className="button button-secondary"
                    onClick={() => void selectImages('folder')}
                    disabled={isImporting}
                  >
                    Selecionar pasta
                  </button>
                  <button
                    type="button"
                    className="button button-secondary"
                    onClick={() => void selectImages('files')}
                    disabled={isImporting}
                  >
                    Selecionar fotografias
                  </button>
                </div>
                <small>
                  Ao selecionar uma pasta, somente fotografias diretamente nela
                  serão consideradas; as subpastas serão ignoradas.
                </small>
                {desktopSelection && (
                  <div className="desktop-image-selection" aria-live="polite">
                    <strong>
                      {desktopSelection.fileNames.length} fotografia(s) selecionada(s)
                    </strong>
                    {desktopSelection.fileNames.length > 0 && (
                      <ul>
                        {desktopSelection.fileNames
                          .slice(0, showAllFileNames ? undefined : 8)
                          .map((fileName, index) => (
                          <li key={`${index}-${fileName}`}>{fileName}</li>
                        ))}
                      </ul>
                    )}
                    {desktopSelection.fileNames.length > 8 && (
                      <button
                        type="button"
                        className="button button-secondary"
                        onClick={() => setShowAllFileNames((showAll) => !showAll)}
                      >
                        {showAllFileNames
                          ? 'Mostrar menos'
                          : `Mostrar os outros ${desktopSelection.fileNames.length - 8} nomes`}
                      </button>
                    )}
                    <button
                      type="button"
                      className="button button-secondary"
                      onClick={() => {
                        setDesktopSelection(null)
                        setShowAllFileNames(false)
                      }}
                      disabled={isImporting}
                    >
                      Remover seleção
                    </button>
                  </div>
                )}
              </div>
            ) : (
              <>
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
                    No modo de desenvolvimento, a API permite apenas pastas dentro
                    das raízes locais autorizadas.
                  </small>
                </label>
                <p className="import-folder-note">
                  São importados somente arquivos diretamente nesta pasta; as
                  subpastas são ignoradas.
                </p>
              </>
            )}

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
                selecione os arquivos novamente para continuar. Os registros já
                confirmados não serão duplicados.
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
                disabled={
                  isImporting ||
                  (desktopMode
                    ? !desktopSelection
                    : directoryPath.trim().length === 0)
                }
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
