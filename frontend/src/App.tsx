import { useEffect, useState } from 'react'
import {
  createOperation,
  deleteOperation,
  listOperations,
  updateOperation,
  type OperationDto,
  type OperationRequest,
} from './services/api'
import OperationDetails from './components/OperationDetails'
import './App.css'

type Notice = { kind: 'success' | 'error'; message: string }

type ActiveDialog =
  | { kind: 'form'; operation: OperationDto | null }
  | { kind: 'delete'; operation: OperationDto }
  | null

function getUserError(error: unknown, fallback: string): string {
  if (error instanceof TypeError) {
    return 'Não foi possível conectar à API. Verifique se ela está em execução e tente novamente.'
  }

  return error instanceof Error ? error.message : fallback
}

function formatDate(value: string): string {
  return new Intl.DateTimeFormat('pt-BR', { dateStyle: 'medium' }).format(
    new Date(value),
  )
}

function App() {
  const [operations, setOperations] = useState<OperationDto[]>([])
  const [isLoading, setIsLoading] = useState(true)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [reloadKey, setReloadKey] = useState(0)
  const [activeDialog, setActiveDialog] = useState<ActiveDialog>(null)
  const [isSaving, setIsSaving] = useState(false)
  const [isDeleting, setIsDeleting] = useState(false)
  const [deleteError, setDeleteError] = useState<string | null>(null)
  const [notice, setNotice] = useState<Notice | null>(null)
  const [selectedOperation, setSelectedOperation] = useState<OperationDto | null>(null)

  useEffect(() => {
    const controller = new AbortController()

    listOperations(controller.signal)
      .then(setOperations)
      .catch((error: unknown) => {
        if (controller.signal.aborted) return
        setLoadError(
          getUserError(error, 'Não foi possível carregar as operações.'),
        )
      })
      .finally(() => {
        if (!controller.signal.aborted) setIsLoading(false)
      })

    return () => controller.abort()
  }, [reloadKey])

  async function handleSave(
    id: number | null,
    request: OperationRequest,
  ): Promise<void> {
    setIsSaving(true)
    setNotice(null)

    try {
      if (id === null) {
        const created = await createOperation(request)
        setOperations((current) => [created, ...current])
        setNotice({ kind: 'success', message: 'Operação criada com sucesso.' })
      } else {
        const updated = await updateOperation(id, request)
        setOperations((current) =>
          current.map((operation) => (operation.id === id ? updated : operation)),
        )
        setNotice({
          kind: 'success',
          message: 'Alterações salvas com sucesso.',
        })
      }

      setActiveDialog(null)
    } finally {
      setIsSaving(false)
    }
  }

  async function handleDelete(operation: OperationDto): Promise<void> {
    setIsDeleting(true)
    setDeleteError(null)

    try {
      await deleteOperation(operation.id)
      setOperations((current) =>
        current.filter((item) => item.id !== operation.id),
      )
      setActiveDialog(null)
      setNotice({ kind: 'success', message: 'Operação excluída com sucesso.' })
    } catch (error: unknown) {
      setDeleteError(getUserError(error, 'Não foi possível excluir a operação.'))
    } finally {
      setIsDeleting(false)
    }
  }

  function openForm(operation: OperationDto | null) {
    setNotice(null)
    setActiveDialog({ kind: 'form', operation })
  }

  function openDelete(operation: OperationDto) {
    setNotice(null)
    setDeleteError(null)
    setActiveDialog({ kind: 'delete', operation })
  }

  function retryLoading() {
    setIsLoading(true)
    setLoadError(null)
    setReloadKey((value) => value + 1)
  }

  return (
    <div className="app-shell">
      <aside className="sidebar">
        <a className="brand" href="/" aria-label="Pulvez, início">
          <span className="brand-mark" aria-hidden="true">
            <svg viewBox="0 0 32 32" fill="none">
              <path
                d="M7 23.5 15.8 6l9.2 17.5h-6.1l-3.1-6.1-3.1 6.1H7Z"
                stroke="currentColor"
                strokeWidth="2.4"
                strokeLinejoin="round"
              />
              <path d="M11 23.5h13" stroke="currentColor" strokeWidth="2.4" />
            </svg>
          </span>
          <span className="brand-copy">
            <strong>Pulvez</strong>
            <small>Gestão agrícola</small>
          </span>
        </a>

        <p className="sidebar-label">GERENCIAMENTO</p>
        <div className="navigation-item" aria-current="page">
          <svg viewBox="0 0 24 24" fill="none" aria-hidden="true">
            <path
              d="M4 7.5 12 3l8 4.5v9L12 21l-8-4.5v-9Z"
              stroke="currentColor"
              strokeWidth="1.7"
              strokeLinejoin="round"
            />
            <path
              d="m4.5 7.7 7.5 4.2 7.5-4.2M12 12v8.5"
              stroke="currentColor"
              strokeWidth="1.7"
              strokeLinejoin="round"
            />
          </svg>
          <span>Operações</span>
        </div>

        <div className="sidebar-footer">
          <span className="local-status-dot" />
          <span>Aplicação local</span>
        </div>
      </aside>

      <div className="main-column">
        <header className="topbar">
          <span className="breadcrumb">
            Pulvez <span>/</span>
            {selectedOperation ? (
              <>
                <button className="breadcrumb-link" onClick={() => setSelectedOperation(null)}>
                  Operações
                </button>
                <span>/</span> {selectedOperation.name}
              </>
            ) : ' Operações'}
          </span>
          <span className="local-badge">
            <span className="local-status-dot" />
            Dados neste computador
          </span>
        </header>

        <main className="page-content">
          {selectedOperation ? (
            <OperationDetails
              operation={selectedOperation}
              onBack={() => setSelectedOperation(null)}
            />
          ) : (
            <>
          <div className="page-heading">
            <div>
              <p className="eyebrow">SEU ESPAÇO DE TRABALHO</p>
              <h1>Operações</h1>
              <p className="page-description">
                Organize operações e fotografias capturadas por drones.
              </p>
            </div>
            <button className="button button-primary" onClick={() => openForm(null)}>
              <span className="button-plus" aria-hidden="true">+</span>
              Nova operação
            </button>
          </div>

          {notice && (
            <div
              className={`notice notice-${notice.kind}`}
              role={notice.kind === 'error' ? 'alert' : 'status'}
            >
              <span>{notice.message}</span>
              <button
                className="notice-close"
                onClick={() => setNotice(null)}
                aria-label="Fechar mensagem"
              >
                ×
              </button>
            </div>
          )}

          <section className="operations-panel" aria-labelledby="operations-title">
            <div className="panel-heading">
              <div>
                <h2 id="operations-title">Todas as operações</h2>
                <p>
                  {isLoading
                    ? 'Carregando operações...'
                    : `${operations.length} ${
                        operations.length === 1 ? 'operação cadastrada' : 'operações cadastradas'
                      }`}
                </p>
              </div>
              {!isLoading && !loadError && operations.length > 0 && (
                <span className="operation-count">{operations.length}</span>
              )}
            </div>

            {isLoading && (
              <div className="loading-state" role="status">
                <span className="loading-spinner" />
                <span>Buscando suas operações...</span>
              </div>
            )}

            {!isLoading && loadError && (
              <div className="state-message state-error" role="alert">
                <div className="state-icon" aria-hidden="true">!</div>
                <h3>Não foi possível carregar as operações</h3>
                <p>{loadError}</p>
                <button
                  className="button button-secondary"
                  onClick={retryLoading}
                >
                  Tentar novamente
                </button>
              </div>
            )}

            {!isLoading && !loadError && operations.length === 0 && (
              <div className="state-message empty-state">
                <div className="empty-illustration" aria-hidden="true">
                  <svg viewBox="0 0 64 64" fill="none">
                    <path
                      d="M9 20.5 32 8l23 12.5v24L32 57 9 44.5v-24Z"
                      stroke="currentColor"
                      strokeWidth="2"
                      strokeLinejoin="round"
                    />
                    <path
                      d="m10 21 22 12 22-12M32 33v23M22 14l22 12"
                      stroke="currentColor"
                      strokeWidth="2"
                      strokeLinejoin="round"
                    />
                    <path d="M25 24h14" stroke="currentColor" strokeWidth="2" />
                  </svg>
                </div>
                <h3>Nenhuma operação por aqui, ainda</h3>
                <p>
                  Crie sua primeira operação para começar a organizar seus
                  trabalhos com fotografias de drones.
                </p>
                <button className="button button-primary" onClick={() => openForm(null)}>
                  Criar primeira operação
                </button>
              </div>
            )}

            {!isLoading && !loadError && operations.length > 0 && (
              <div className="operation-list">
                {operations.map((operation) => (
                  <article className="operation-item" key={operation.id}>
                    <div className="operation-symbol" aria-hidden="true">
                      {operation.name.trim().charAt(0).toLocaleUpperCase('pt-BR')}
                    </div>
                    <div className="operation-details">
                      <h3>{operation.name}</h3>
                      <p className="operation-description">
                        {operation.description || 'Sem descrição'}
                      </p>
                      <div className="operation-dates">
                        <span>Criada em {formatDate(operation.createdAt)}</span>
                        <span>Atualizada em {formatDate(operation.updatedAt)}</span>
                      </div>
                    </div>
                    <div className="operation-actions">
                      <button
                        className="button button-secondary"
                        onClick={() => {
                          setNotice(null)
                          setSelectedOperation(operation)
                        }}
                        aria-label={`Gerenciar zonas de ${operation.name}`}
                      >
                        Zonas
                      </button>
                      <button
                        className="button button-secondary"
                        onClick={() => openForm(operation)}
                        aria-label={`Editar ${operation.name}`}
                      >
                        Editar
                      </button>
                      <button
                        className="button button-danger-ghost"
                        onClick={() => openDelete(operation)}
                        aria-label={`Excluir ${operation.name}`}
                      >
                        Excluir
                      </button>
                    </div>
                  </article>
                ))}
              </div>
            )}
          </section>
            </>
          )}

          <footer className="page-footer">
            <span>Pulvez</span>
            <span>Suas informações permanecem no seu computador.</span>
          </footer>
        </main>
      </div>

      {activeDialog?.kind === 'form' && (
        <OperationFormDialog
          key={activeDialog.operation?.id ?? 'new-operation'}
          operation={activeDialog.operation}
          isSaving={isSaving}
          onClose={() => setActiveDialog(null)}
          onSubmit={(request) =>
            handleSave(activeDialog.operation?.id ?? null, request)
          }
        />
      )}

      {activeDialog?.kind === 'delete' && (
        <DeleteDialog
          operation={activeDialog.operation}
          isDeleting={isDeleting}
          error={deleteError}
          onClose={() => setActiveDialog(null)}
          onConfirm={() => handleDelete(activeDialog.operation)}
        />
      )}
    </div>
  )
}

type OperationFormDialogProps = {
  operation: OperationDto | null
  isSaving: boolean
  onClose: () => void
  onSubmit: (request: OperationRequest) => Promise<void>
}

function OperationFormDialog({
  operation,
  isSaving,
  onClose,
  onSubmit,
}: OperationFormDialogProps) {
  const [name, setName] = useState(operation?.name ?? '')
  const [description, setDescription] = useState(operation?.description ?? '')
  const [error, setError] = useState<string | null>(null)

  async function submit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setError(null)

    if (!name.trim()) {
      setError('Informe o nome da operação.')
      return
    }

    try {
      await onSubmit({ name: name.trim(), description: description.trim() })
    } catch (submitError: unknown) {
      setError(getUserError(submitError, 'Não foi possível salvar a operação.'))
    }
  }

  return (
    <div className="dialog-backdrop">
      <section
        className="dialog-card"
        role="dialog"
        aria-modal="true"
        aria-labelledby="operation-dialog-title"
      >
        <div className="dialog-heading">
          <div>
            <p className="eyebrow">{operation ? 'ATUALIZAÇÃO' : 'NOVO CADASTRO'}</p>
            <h2 id="operation-dialog-title">
              {operation ? 'Editar operação' : 'Nova operação'}
            </h2>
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
          {operation
            ? 'Atualize as informações desta operação.'
            : 'Dê um nome para identificar esta operação.'}
        </p>

        <form onSubmit={submit}>
          <label className="form-field">
            <span>Nome da operação <span className="required-mark">*</span></span>
            <input
              autoFocus
              value={name}
              onChange={(event) => setName(event.target.value)}
              placeholder="Ex.: Fazenda Santa Clara"
              maxLength={200}
              required
            />
          </label>

          <label className="form-field">
            <span>Descrição <span className="optional-label">Opcional</span></span>
            <textarea
              value={description}
              onChange={(event) => setDescription(event.target.value)}
              placeholder="Adicione detalhes para identificar este trabalho."
              maxLength={2000}
              rows={4}
            />
            <small>{description.length}/2000 caracteres</small>
          </label>

          {error && <p className="dialog-error" role="alert">{error}</p>}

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
              {isSaving ? 'Salvando...' : operation ? 'Salvar alterações' : 'Criar operação'}
            </button>
          </div>
        </form>
      </section>
    </div>
  )
}

type DeleteDialogProps = {
  operation: OperationDto
  isDeleting: boolean
  error: string | null
  onClose: () => void
  onConfirm: () => void
}

function DeleteDialog({
  operation,
  isDeleting,
  error,
  onClose,
  onConfirm,
}: DeleteDialogProps) {
  return (
    <div className="dialog-backdrop">
      <section
        className="dialog-card delete-dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby="delete-dialog-title"
      >
        <div className="delete-icon" aria-hidden="true">!</div>
        <h2 id="delete-dialog-title">Excluir operação?</h2>
        <p>
          Você está prestes a excluir <strong>{operation.name}</strong>. Essa
          ação também remove as imagens, zonas e talhões associados e não pode
          ser desfeita.
        </p>
        {error && <p className="dialog-error" role="alert">{error}</p>}
        <div className="dialog-actions">
          <button
            className="button button-secondary"
            onClick={onClose}
            disabled={isDeleting}
          >
            Manter operação
          </button>
          <button
            className="button button-danger"
            onClick={onConfirm}
            disabled={isDeleting}
          >
            {isDeleting ? 'Excluindo...' : 'Excluir operação'}
          </button>
        </div>
      </section>
    </div>
  )
}

export default App
