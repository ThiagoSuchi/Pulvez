import { useEffect, useState } from 'react'
import {
  createZone,
  deleteZone,
  listZones,
  updateZone,
  type OperationDto,
  type ZoneDto,
  type ZoneRequest,
} from '../services/api'
import LotManagement from './LotManagement'
import ImageImportDialog from './ImageImportDialog'
import ZoneGallery from './ZoneGallery'

type DialogState =
  | { kind: 'form'; zone: ZoneDto | null }
  | { kind: 'delete'; zone: ZoneDto }
  | null

type OperationDetailsProps = {
  operation: OperationDto
  onBack: () => void
}

function getUserError(error: unknown, fallback: string): string {
  if (error instanceof TypeError) {
    return 'Não foi possível conectar à API. Verifique se ela está em execução e tente novamente.'
  }

  return error instanceof Error ? error.message : fallback
}

function OperationDetails({ operation, onBack }: OperationDetailsProps) {
  const [zones, setZones] = useState<ZoneDto[]>([])
  const [isLoading, setIsLoading] = useState(true)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [reloadKey, setReloadKey] = useState(0)
  const [dialog, setDialog] = useState<DialogState>(null)
  const [isSaving, setIsSaving] = useState(false)
  const [isDeleting, setIsDeleting] = useState(false)
  const [dialogError, setDialogError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [isImageImportOpen, setIsImageImportOpen] = useState(false)
  const [selectedZone, setSelectedZone] = useState<ZoneDto | null>(null)

  useEffect(() => {
    const controller = new AbortController()

    listZones(operation.id, controller.signal)
      .then(setZones)
      .catch((error: unknown) => {
        if (!controller.signal.aborted) {
          setLoadError(getUserError(error, 'Não foi possível carregar as zonas.'))
        }
      })
      .finally(() => {
        if (!controller.signal.aborted) setIsLoading(false)
      })

    return () => controller.abort()
  }, [operation.id, reloadKey])

  async function handleSave(zoneId: number | null, request: ZoneRequest) {
    setIsSaving(true)
    setNotice(null)
    try {
      if (zoneId === null) {
        const created = await createZone(operation.id, request)
        setZones((current) => [...current, created])
        setNotice('Zona criada com sucesso.')
      } else {
        const updated = await updateZone(operation.id, zoneId, request)
        setZones((current) =>
          current.map((zone) => (zone.id === zoneId ? updated : zone)),
        )
        setNotice('Alterações salvas com sucesso.')
      }
      setDialog(null)
    } finally {
      setIsSaving(false)
    }
  }

  async function handleDelete(zone: ZoneDto) {
    setIsDeleting(true)
    setDialogError(null)
    try {
      await deleteZone(operation.id, zone.id)
      setZones((current) => current.filter((item) => item.id !== zone.id))
      setDialog(null)
      setNotice('Zona excluída com sucesso.')
    } catch (error: unknown) {
      setDialogError(getUserError(error, 'Não foi possível excluir a zona.'))
    } finally {
      setIsDeleting(false)
    }
  }

  function retryLoading() {
    setIsLoading(true)
    setLoadError(null)
    setReloadKey((value) => value + 1)
  }

  return (
    <>
      <div className="page-heading">
        <div>
          <button
            className="back-link"
            onClick={() => {
              if (selectedZone) {
                setSelectedZone(null)
              } else {
                onBack()
              }
            }}
          >
            {selectedZone ? '← Voltar para zonas' : '← Voltar para operações'}
          </button>
          <p className="eyebrow">{selectedZone ? 'GALERIA DA ZONA' : 'OPERAÇÃO'}</p>
          <h1>{selectedZone?.name ?? operation.name}</h1>
          <p className="page-description">
            {selectedZone
              ? 'Fotografias importadas nesta zona.'
              : 'Gerencie as zonas geográficas desta operação.'}
          </p>
        </div>
        {!selectedZone && (
          <div className="page-heading-actions">
            <button
              className="button button-secondary"
              onClick={() => setIsImageImportOpen(true)}
            >
              Importar fotografias
            </button>
            <button
              className="button button-primary"
              onClick={() => {
                setDialogError(null)
                setDialog({ kind: 'form', zone: null })
              }}
            >
              <span className="button-plus" aria-hidden="true">+</span>
              Nova zona
            </button>
          </div>
        )}
      </div>

      {notice && (
        <div className="notice notice-success" role="status">
          <span>{notice}</span>
          <button
            className="notice-close"
            onClick={() => setNotice(null)}
            aria-label="Fechar mensagem"
          >
            ×
          </button>
        </div>
      )}

      {selectedZone ? (
        <ZoneGallery
          key={selectedZone.id}
          operationId={operation.id}
          zone={selectedZone}
        />
      ) : (
      <section className="operations-panel" aria-labelledby="zones-title">
        <div className="panel-heading">
          <div>
            <h2 id="zones-title">Zonas da operação</h2>
            <p>
              {isLoading
                ? 'Carregando zonas...'
                : `${zones.length} ${zones.length === 1 ? 'zona cadastrada' : 'zonas cadastradas'}`}
            </p>
          </div>
          {!isLoading && !loadError && zones.length > 0 && (
            <span className="operation-count">{zones.length}</span>
          )}
        </div>

        {isLoading && (
          <div className="loading-state" role="status">
            <span className="loading-spinner" />
            <span>Buscando as zonas desta operação...</span>
          </div>
        )}

        {!isLoading && loadError && (
          <div className="state-message state-error" role="alert">
            <div className="state-icon" aria-hidden="true">!</div>
            <h3>Não foi possível carregar as zonas</h3>
            <p>{loadError}</p>
            <button className="button button-secondary" onClick={retryLoading}>
              Tentar novamente
            </button>
          </div>
        )}

        {!isLoading && !loadError && zones.length === 0 && (
          <div className="state-message empty-state">
            <div className="empty-illustration" aria-hidden="true">
              <svg viewBox="0 0 64 64" fill="none">
                <path
                  d="M9 17h46v30H9zM9 27h46M20 17v30"
                  stroke="currentColor"
                  strokeWidth="2"
                  strokeLinejoin="round"
                />
              </svg>
            </div>
            <h3>Nenhuma zona cadastrada</h3>
            <p>Crie zonas para organizar as regiões desta operação.</p>
            <button
              className="button button-primary"
              onClick={() => setDialog({ kind: 'form', zone: null })}
            >
              Criar primeira zona
            </button>
          </div>
        )}

        {!isLoading && !loadError && zones.length > 0 && (
          <div className="operation-list">
            {zones.map((zone) => (
              <article className="operation-item zone-item" key={zone.id}>
                <div className="operation-symbol" aria-hidden="true">Z</div>
                <div className="operation-details">
                  <h3>
                    <button
                      className="zone-title-button"
                      onClick={() => setSelectedZone(zone)}
                    >
                      {zone.name}
                    </button>
                  </h3>
                  <p className="operation-description">
                    Criada em {new Intl.DateTimeFormat('pt-BR', { dateStyle: 'medium' }).format(new Date(zone.createdAt))}
                  </p>
                </div>
                <div className="operation-actions">
                  <button
                    className="button button-secondary"
                    onClick={() => setSelectedZone(zone)}
                    aria-label={`Ver fotografias da zona ${zone.name}`}
                  >
                    Fotografias
                  </button>
                  <button
                    className="button button-secondary"
                    onClick={() => {
                      setDialogError(null)
                      setDialog({ kind: 'form', zone })
                    }}
                    aria-label={`Editar ${zone.name}`}
                  >
                    Editar
                  </button>
                  <button
                    className="button button-danger-ghost"
                    onClick={() => {
                      setDialogError(null)
                      setDialog({ kind: 'delete', zone })
                    }}
                    aria-label={`Excluir ${zone.name}`}
                  >
                    Excluir
                  </button>
                </div>
              </article>
            ))}
          </div>
        )}
      </section>
      )}

      {!selectedZone && <LotManagement operation={operation} zones={zones} />}

      {isImageImportOpen && (
        <ImageImportDialog
          operationId={operation.id}
          zones={zones}
          onClose={() => setIsImageImportOpen(false)}
        />
      )}

      {dialog?.kind === 'form' && (
        <ZoneFormDialog
          key={dialog.zone?.id ?? 'new-zone'}
          zone={dialog.zone}
          isSaving={isSaving}
          error={dialogError}
          onClose={() => setDialog(null)}
          onSubmit={async (request) => {
            try {
              await handleSave(dialog.zone?.id ?? null, request)
            } catch (error: unknown) {
              setDialogError(getUserError(error, 'Não foi possível salvar a zona.'))
            }
          }}
        />
      )}

      {dialog?.kind === 'delete' && (
        <section className="dialog-backdrop">
          <div
            className="dialog-card delete-dialog"
            role="alertdialog"
            aria-modal="true"
            aria-labelledby="delete-zone-title"
          >
            <div className="delete-icon" aria-hidden="true">!</div>
            <h2 id="delete-zone-title">Excluir zona?</h2>
            <p>
              Deseja excluir <strong>{dialog.zone.name}</strong>? Zonas com talhões
              ou imagens vinculados não podem ser excluídas.
            </p>
            {dialogError && <p className="dialog-error" role="alert">{dialogError}</p>}
            <div className="dialog-actions">
              <button
                className="button button-secondary"
                onClick={() => setDialog(null)}
                disabled={isDeleting}
              >
                Cancelar
              </button>
              <button
                className="button button-danger"
                onClick={() => void handleDelete(dialog.zone)}
                disabled={isDeleting}
              >
                {isDeleting ? 'Excluindo...' : 'Excluir zona'}
              </button>
            </div>
          </div>
        </section>
      )}
    </>
  )
}

type ZoneFormDialogProps = {
  zone: ZoneDto | null
  isSaving: boolean
  error: string | null
  onClose: () => void
  onSubmit: (request: ZoneRequest) => Promise<void>
}

function ZoneFormDialog({
  zone,
  isSaving,
  error,
  onClose,
  onSubmit,
}: ZoneFormDialogProps) {
  const [name, setName] = useState(zone?.name ?? '')
  const [validationError, setValidationError] = useState<string | null>(null)

  async function submit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setValidationError(null)
    if (!name.trim()) {
      setValidationError('Informe o nome da zona.')
      return
    }
    await onSubmit({ name: name.trim() })
  }

  return (
    <div className="dialog-backdrop">
      <section
        className="dialog-card"
        role="dialog"
        aria-modal="true"
        aria-labelledby="zone-dialog-title"
      >
        <div className="dialog-heading">
          <div>
            <p className="eyebrow">{zone ? 'ATUALIZAÇÃO' : 'NOVO CADASTRO'}</p>
            <h2 id="zone-dialog-title">{zone ? 'Editar zona' : 'Nova zona'}</h2>
          </div>
          <button
            className="dialog-close"
            onClick={onClose}
            disabled={isSaving}
            aria-label="Fechar"
          >
            ×
          </button>
        </div>
        <p className="dialog-description">
          {zone ? 'Atualize o nome desta zona.' : 'Informe um nome para identificar a região.'}
        </p>
        <form onSubmit={(event) => void submit(event)}>
          <label className="form-field">
            <span>Nome da zona <span className="required-mark">*</span></span>
            <input
              autoFocus
              value={name}
              onChange={(event) => setName(event.target.value)}
              placeholder="Ex.: Região Norte"
              maxLength={200}
              required
            />
          </label>
          {(validationError || error) && (
            <p className="dialog-error" role="alert">{validationError ?? error}</p>
          )}
          <div className="dialog-actions">
            <button
              type="button"
              className="button button-secondary"
              onClick={onClose}
              disabled={isSaving}
            >
              Cancelar
            </button>
            <button type="submit" className="button button-primary" disabled={isSaving}>
              {isSaving ? 'Salvando...' : zone ? 'Salvar alterações' : 'Criar zona'}
            </button>
          </div>
        </form>
      </section>
    </div>
  )
}

export default OperationDetails
