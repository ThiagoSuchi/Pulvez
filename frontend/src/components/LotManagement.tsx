import { useEffect, useState } from 'react'
import {
  createLot,
  deleteLot,
  listDeletedLots,
  listLots,
  restoreLot,
  updateLot,
  type LotDto,
  type LotRequest,
  type OperationDto,
  type ZoneDto,
} from '../services/api'

type LotDialog =
  | { kind: 'form'; lot: LotDto | null }
  | { kind: 'delete'; lot: LotDto }
  | null

type LotManagementProps = {
  operation: OperationDto
  zones: ZoneDto[]
}

function getError(error: unknown, fallback: string): string {
  if (error instanceof TypeError) {
    return 'Não foi possível conectar à API. Verifique se ela está em execução.'
  }

  return error instanceof Error ? error.message : fallback
}

function formatDate(value: string | null): string {
  if (value === null) return '—'
  return new Intl.DateTimeFormat('pt-BR', { dateStyle: 'medium' }).format(
    new Date(value),
  )
}

function LotManagement({ operation, zones }: LotManagementProps) {
  const [lots, setLots] = useState<LotDto[]>([])
  const [deletedLots, setDeletedLots] = useState<LotDto[]>([])
  const [isLoading, setIsLoading] = useState(true)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [reloadKey, setReloadKey] = useState(0)
  const [dialog, setDialog] = useState<LotDialog>(null)
  const [dialogError, setDialogError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  const [isSaving, setIsSaving] = useState(false)
  const [isDeleting, setIsDeleting] = useState(false)
  const [restoringId, setRestoringId] = useState<number | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    Promise.all([
      listLots(operation.id, controller.signal),
      listDeletedLots(operation.id, controller.signal),
    ])
      .then(([active, deleted]) => {
        setLots(active)
        setDeletedLots(deleted)
      })
      .catch((error: unknown) => {
        if (!controller.signal.aborted) {
          setLoadError(getError(error, 'Não foi possível carregar os talhões.'))
        }
      })
      .finally(() => {
        if (!controller.signal.aborted) setIsLoading(false)
      })

    return () => controller.abort()
  }, [operation.id, reloadKey])

  async function saveLot(lotId: number | null, request: LotRequest) {
    setIsSaving(true)
    setDialogError(null)
    setNotice(null)
    try {
      if (lotId === null) {
        const created = await createLot(operation.id, request)
        setLots((current) => [...current, created])
        setNotice('Talhão criado com sucesso.')
      } else {
        const updated = await updateLot(operation.id, lotId, request)
        setLots((current) => current.map((lot) => lot.id === lotId ? updated : lot))
        setNotice('Talhão atualizado com sucesso.')
      }
      setDialog(null)
    } catch (error: unknown) {
      setDialogError(getError(error, 'Não foi possível salvar o talhão.'))
    } finally {
      setIsSaving(false)
    }
  }

  async function confirmDelete(lot: LotDto) {
    setIsDeleting(true)
    setDialogError(null)
    try {
      await deleteLot(operation.id, lot.id)
      setLots((current) => current.filter((item) => item.id !== lot.id))
      setDeletedLots((current) => [
        { ...lot, isDeleted: true, deletedAt: new Date().toISOString() },
        ...current,
      ])
      setDialog(null)
      setNotice('Talhão movido para a lixeira. Os dados e as seleções foram preservados.')
    } catch (error: unknown) {
      setDialogError(getError(error, 'Não foi possível excluir o talhão.'))
    } finally {
      setIsDeleting(false)
    }
  }

  async function handleRestore(lot: LotDto) {
    setRestoringId(lot.id)
    setActionError(null)
    try {
      const restored = await restoreLot(operation.id, lot.id)
      setDeletedLots((current) => current.filter((item) => item.id !== lot.id))
      setLots((current) => [...current, restored])
      setNotice(`Talhão “${lot.name}” restaurado sem recalcular as seleções.`)
    } catch (error: unknown) {
      setActionError(getError(error, 'Não foi possível restaurar o talhão.'))
    } finally {
      setRestoringId(null)
    }
  }

  function retryLoading() {
    setIsLoading(true)
    setLoadError(null)
    setReloadKey((value) => value + 1)
  }

  const knownZoneIds = new Set(zones.map((zone) => zone.id))
  const groups = [
    ...zones.map((zone) => ({
      id: zone.id,
      name: zone.name,
      lots: lots.filter((lot) => lot.zoneId === zone.id),
    })),
    {
      id: null,
      name: 'Sem zona (reconciliação)',
      lots: lots.filter((lot) => lot.zoneId === null || !knownZoneIds.has(lot.zoneId)),
    },
  ].filter((group) => group.lots.length > 0)

  return (
    <section className="lot-management" aria-labelledby="lots-title">
      <div className="lot-section-heading">
        <div>
          <p className="eyebrow">ÁREAS AGRÍCOLAS</p>
          <h2 id="lots-title">Talhões</h2>
          <p>Organizados por zona.</p>
        </div>
        <button
          className="button button-primary"
          onClick={() => {
            setDialogError(null)
            setDialog({ kind: 'form', lot: null })
          }}
          disabled={zones.length === 0}
        >
          <span className="button-plus" aria-hidden="true">+</span>
          Novo talhão
        </button>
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

      {actionError && (
        <div className="notice notice-error" role="alert">
          <span>{actionError}</span>
          <button
            className="notice-close"
            onClick={() => setActionError(null)}
            aria-label="Fechar mensagem"
          >
            ×
          </button>
        </div>
      )}

      {isLoading && (
        <div className="loading-state" role="status">
          <span className="loading-spinner" />
          <span>Carregando talhões...</span>
        </div>
      )}

      {!isLoading && loadError && (
        <div className="state-message state-error" role="alert">
          <div className="state-icon" aria-hidden="true">!</div>
          <h3>Não foi possível carregar os talhões</h3>
          <p>{loadError}</p>
          <button className="button button-secondary" onClick={retryLoading}>
            Tentar novamente
          </button>
        </div>
      )}

      {!isLoading && !loadError && zones.length === 0 && (
        <div className="lot-info-message" role="status">
          Cadastre uma zona antes de criar talhões.
        </div>
      )}

      {!isLoading && !loadError && zones.length > 0 && groups.length === 0 && (
        <div className="lot-info-message">
          Nenhum talhão ativo. Crie um talhão para começar.
        </div>
      )}

      {!isLoading && !loadError && groups.length > 0 && (
        <div className="lot-groups">
          {groups.map((group) => (
            <section className="lot-group" key={group.id ?? 'unassigned'}>
              <h3>{group.name}</h3>
              <div className="lot-list">
                {group.lots.map((lot) => (
                  <article className="lot-item" key={lot.id}>
                    <div className="operation-symbol" aria-hidden="true">T</div>
                    <div className="operation-details">
                      <h4>{lot.name}</h4>
                      <p className="operation-description">
                        {lot.description || 'Sem descrição'}
                      </p>
                    </div>
                    <div className="operation-actions">
                      <button
                        className="button button-secondary"
                        onClick={() => {
                          setDialogError(null)
                          setDialog({ kind: 'form', lot })
                        }}
                        aria-label={`Editar ${lot.name}`}
                      >
                        Editar
                      </button>
                      <button
                        className="button button-danger-ghost"
                        onClick={() => {
                          setDialogError(null)
                          setDialog({ kind: 'delete', lot })
                        }}
                        aria-label={`Excluir ${lot.name}`}
                      >
                        Excluir
                      </button>
                    </div>
                  </article>
                ))}
              </div>
            </section>
          ))}
        </div>
      )}

      <details className="lot-trash">
        <summary>
          Lixeira de talhões
          <span>{deletedLots.length}</span>
        </summary>
        {deletedLots.length === 0 ? (
          <p className="lot-info-message">A lixeira está vazia.</p>
        ) : (
          <div className="lot-list">
            {deletedLots.map((lot) => (
              <article className="lot-item deleted-lot-item" key={lot.id}>
                <div className="operation-symbol" aria-hidden="true">T</div>
                <div className="operation-details">
                  <h4>{lot.name}</h4>
                  <p className="operation-description">
                    {lot.zoneName ?? 'Zona pendente'} · Excluído em {formatDate(lot.deletedAt)}
                  </p>
                </div>
                <button
                  className="button button-secondary"
                  onClick={() => void handleRestore(lot)}
                  disabled={restoringId === lot.id}
                >
                  {restoringId === lot.id ? 'Restaurando...' : 'Restaurar'}
                </button>
              </article>
            ))}
          </div>
        )}
      </details>

      {dialog?.kind === 'form' && (
        <LotFormDialog
          key={dialog.lot?.id ?? 'new-lot'}
          lot={dialog.lot}
          zones={zones}
          isSaving={isSaving}
          error={dialogError}
          onClose={() => setDialog(null)}
          onSubmit={(request) => saveLot(dialog.lot?.id ?? null, request)}
        />
      )}

      {dialog?.kind === 'delete' && (
        <div className="dialog-backdrop">
          <section
            className="dialog-card delete-dialog"
            role="alertdialog"
            aria-modal="true"
            aria-labelledby="delete-lot-title"
          >
            <div className="delete-icon" aria-hidden="true">!</div>
            <h2 id="delete-lot-title">Mover talhão para a lixeira?</h2>
            <p>
              <strong>{dialog.lot.name}</strong> poderá ser restaurado. A geometria,
              as seleções e os arquivos de imagem serão preservados.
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
                onClick={() => void confirmDelete(dialog.lot)}
                disabled={isDeleting}
              >
                {isDeleting ? 'Excluindo...' : 'Mover para lixeira'}
              </button>
            </div>
          </section>
        </div>
      )}
    </section>
  )
}

type LotFormDialogProps = {
  lot: LotDto | null
  zones: ZoneDto[]
  isSaving: boolean
  error: string | null
  onClose: () => void
  onSubmit: (request: LotRequest) => Promise<void>
}

function LotFormDialog({
  lot,
  zones,
  isSaving,
  error,
  onClose,
  onSubmit,
}: LotFormDialogProps) {
  const [name, setName] = useState(lot?.name ?? '')
  const [description, setDescription] = useState(lot?.description ?? '')
  const [zoneId, setZoneId] = useState(lot?.zoneId?.toString() ?? '')
  const [validationError, setValidationError] = useState<string | null>(null)

  async function submit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setValidationError(null)
    if (!name.trim()) {
      setValidationError('Informe o nome do talhão.')
      return
    }
    const selectedZoneId = Number(zoneId)
    if (!Number.isInteger(selectedZoneId) || selectedZoneId <= 0) {
      setValidationError('Selecione uma zona.')
      return
    }
    await onSubmit({
      name: name.trim(),
      description: description.trim() || null,
      zoneId: selectedZoneId,
      boundary: lot?.boundary ?? null,
    })
  }

  return (
    <div className="dialog-backdrop">
      <section
        className="dialog-card"
        role="dialog"
        aria-modal="true"
        aria-labelledby="lot-dialog-title"
      >
        <div className="dialog-heading">
          <div>
            <p className="eyebrow">{lot ? 'ATUALIZAÇÃO' : 'NOVO CADASTRO'}</p>
            <h2 id="lot-dialog-title">{lot ? 'Editar talhão' : 'Novo talhão'}</h2>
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
          Informe os dados do talhão e selecione a zona correspondente.
        </p>
        <form onSubmit={(event) => void submit(event)}>
          <label className="form-field">
            <span>Nome do talhão <span className="required-mark">*</span></span>
            <input
              autoFocus
              value={name}
              onChange={(event) => setName(event.target.value)}
              placeholder="Ex.: Talhão 01"
              maxLength={200}
              required
            />
          </label>
          <label className="form-field">
            <span>Zona <span className="required-mark">*</span></span>
            <select
              value={zoneId}
              onChange={(event) => setZoneId(event.target.value)}
              disabled={lot?.zoneId !== null && lot?.zoneId !== undefined}
              required
            >
              <option value="">Selecione uma zona</option>
              {zones.map((zone) => (
                <option value={zone.id} key={zone.id}>{zone.name}</option>
              ))}
            </select>
            {lot?.zoneId !== null && lot?.zoneId !== undefined && (
              <small>A zona do talhão não pode ser alterada.</small>
            )}
          </label>
          <label className="form-field">
            <span>Descrição <span className="optional-label">Opcional</span></span>
            <textarea
              value={description}
              onChange={(event) => setDescription(event.target.value)}
              placeholder="Detalhes para identificar este talhão."
              maxLength={2000}
              rows={3}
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
              {isSaving ? 'Salvando...' : lot ? 'Salvar alterações' : 'Criar talhão'}
            </button>
          </div>
        </form>
      </section>
    </div>
  )
}

export default LotManagement
