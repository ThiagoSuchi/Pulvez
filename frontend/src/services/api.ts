export type OperationDto = {
  id: number
  name: string
  description: string | null
  createdAt: string
  updatedAt: string
}

export type OperationRequest = {
  name: string
  description: string
}

export type ZoneDto = {
  id: number
  operationId: number
  name: string
  createdAt: string
}

export type ZoneRequest = {
  name: string
}

export type ZoneImageDto = {
  id: number
  fileName: string
  fileSize: number
  capturedAt: string | null
  latitude: number | null
  longitude: number | null
  importedAt: string
  metadataStatus: string
}

export type ZoneImagesPageDto = {
  items: ZoneImageDto[]
  page: number
  pageSize: number
  totalCount: number
}

export type GeoJsonPolygon = {
  type: 'Polygon'
  coordinates: number[][][]
}

export type LotDto = {
  id: number
  operationId: number
  zoneId: number | null
  zoneName: string | null
  name: string
  description: string | null
  boundary: GeoJsonPolygon | null
  createdAt: string
  isDeleted: boolean
  deletedAt: string | null
}

export type LotRequest = {
  name: string
  description: string | null
  zoneId: number
  boundary: GeoJsonPolygon | null
}

export type LotImageSelectionDto = {
  lotId: number
  imageId: number
  fileName: string
  zoneId: number
  state: 'Automatic' | 'ManualIncluded' | 'ManualExcluded'
  updatedAt: string
}

export type ImageImportRequest = {
  directoryPath: string | null
  zoneId: number | null
  selectionId?: string
}

export type DesktopImageSelection = {
  selectionId: string
  fileNames: string[]
}

type DesktopSelectionMessage = {
  type: 'selection-result'
  requestId: string
  selectionId?: string | null
  fileNames?: string[]
  error?: string
}

type DesktopWebView = {
  postMessage: (message: unknown) => void
  addEventListener: (
    type: 'message',
    listener: (event: MessageEvent<unknown>) => void,
  ) => void
  removeEventListener: (
    type: 'message',
    listener: (event: MessageEvent<unknown>) => void,
  ) => void
}

declare global {
  interface Window {
    chrome?: { webview?: DesktopWebView }
  }
}

export type ImageImportProgress = {
  found: number
  processed: number
  imported: number
  duplicates: number
  errors: number
  currentFile: string | null
  lastError: string | null
  isComplete: boolean
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null
}

async function getErrorMessage(response: Response): Promise<string> {
  const bodyText = await response.text()
  let body: unknown

  try {
    body = JSON.parse(bodyText)
  } catch {
    return `A solicitação falhou (HTTP ${response.status}).`
  }

  if (!isRecord(body)) {
    return `A solicitação falhou (HTTP ${response.status}).`
  }

  if (isRecord(body.errors)) {
    const validationMessages = Object.values(body.errors)
      .flatMap((value) => (Array.isArray(value) ? value : []))
      .filter((value): value is string => typeof value === 'string')

    if (validationMessages.length > 0) {
      return validationMessages.join(' ')
    }
  }

  if (typeof body.detail === 'string') return body.detail
  if (typeof body.title === 'string') return body.title
  return `A solicitação falhou (HTTP ${response.status}).`
}

async function requestJson<T>(
  path: string,
  init: RequestInit = {},
): Promise<T> {
  const response = await fetch(path, {
    ...init,
    headers: {
      'Content-Type': 'application/json',
      ...init.headers,
    },
  })

  if (!response.ok) {
    throw new Error(await getErrorMessage(response))
  }

  return (await response.json()) as T
}

export async function checkApiConnection(signal: AbortSignal): Promise<void> {
  const response = await fetch('/api/health', { signal })

  if (!response.ok) {
    throw new Error(`A API respondeu com o status HTTP ${response.status}.`)
  }
}

export function isDesktopShell(): boolean {
  return typeof window !== 'undefined' && window.chrome?.webview !== undefined
}

export function selectDesktopImages(
  kind: 'folder' | 'files',
): Promise<DesktopImageSelection | null> {
  const webView = window.chrome?.webview
  if (!webView) {
    return Promise.reject(new Error('A seleção nativa está disponível somente no aplicativo desktop.'))
  }

  const requestId = crypto.randomUUID()
  return new Promise((resolve, reject) => {
    const onMessage = (event: MessageEvent<unknown>) => {
      if (
        !isRecord(event.data) ||
        event.data.type !== 'selection-result' ||
        event.data.requestId !== requestId
      ) {
        return
      }

      webView.removeEventListener('message', onMessage)
      const message = event.data as DesktopSelectionMessage
      if (message.error) {
        reject(new Error(message.error))
      } else if (!message.selectionId) {
        resolve(null)
      } else if (
        !Array.isArray(message.fileNames) ||
        !message.fileNames.every((fileName) => typeof fileName === 'string')
      ) {
        reject(new Error('O aplicativo desktop retornou uma seleção inválida.'))
      } else {
        resolve({
          selectionId: message.selectionId,
          fileNames: message.fileNames,
        })
      }
    }

    webView.addEventListener('message', onMessage)
    try {
      webView.postMessage({
        type: kind === 'folder' ? 'select-folder' : 'select-files',
        requestId,
      })
    } catch (error: unknown) {
      webView.removeEventListener('message', onMessage)
      reject(error)
    }
  })
}

export async function importImages(
  operationId: number,
  request: ImageImportRequest,
  onProgress: (progress: ImageImportProgress) => void,
  signal?: AbortSignal,
): Promise<ImageImportProgress> {
  const response = await fetch(`/api/operations/${operationId}/images/import`, {
    method: 'POST',
    headers: {
      Accept: 'application/x-ndjson',
      'Content-Type': 'application/json',
    },
    body: JSON.stringify(request),
    signal,
  })

  if (!response.ok) {
    throw new Error(await getErrorMessage(response))
  }
  if (!response.body) {
    throw new Error('A API não retornou o progresso da importação.')
  }

  const reader = response.body.getReader()
  const decoder = new TextDecoder()
  let buffer = ''
  let latestProgress: ImageImportProgress | null = null

  function publishLine(line: string): ImageImportProgress | null {
    if (!line.trim()) return null
    const value: unknown = JSON.parse(line)
    if (
      !isRecord(value) ||
      !Number.isFinite(value.found) ||
      !Number.isFinite(value.processed) ||
      !Number.isFinite(value.imported) ||
      !Number.isFinite(value.duplicates) ||
      !Number.isFinite(value.errors) ||
      typeof value.isComplete !== 'boolean'
    ) {
      throw new Error('A API retornou um progresso de importação inválido.')
    }

    const progress: ImageImportProgress = {
      found: value.found as number,
      processed: value.processed as number,
      imported: value.imported as number,
      duplicates: value.duplicates as number,
      errors: value.errors as number,
      currentFile: typeof value.currentFile === 'string' ? value.currentFile : null,
      lastError: typeof value.lastError === 'string' ? value.lastError : null,
      isComplete: value.isComplete,
    }
    onProgress(progress)
    return progress
  }

  while (true) {
    const { done, value } = await reader.read()
    buffer += decoder.decode(value, { stream: !done })
    const lines = buffer.split('\n')
    buffer = lines.pop() ?? ''
    for (const line of lines) {
      latestProgress = publishLine(line) ?? latestProgress
    }
    if (done) break
  }
  latestProgress = publishLine(buffer) ?? latestProgress

  if (!latestProgress?.isComplete) {
    throw new Error('A importação terminou sem retornar um resumo final.')
  }

  return latestProgress
}

export function listOperations(signal?: AbortSignal): Promise<OperationDto[]> {
  return requestJson<OperationDto[]>('/api/operations', { signal })
}

export function createOperation(
  operation: OperationRequest,
): Promise<OperationDto> {
  return requestJson<OperationDto>('/api/operations', {
    method: 'POST',
    body: JSON.stringify(operation),
  })
}

export function updateOperation(
  id: number,
  operation: OperationRequest,
): Promise<OperationDto> {
  return requestJson<OperationDto>(`/api/operations/${id}`, {
    method: 'PUT',
    body: JSON.stringify(operation),
  })
}

export async function deleteOperation(id: number): Promise<void> {
  const response = await fetch(`/api/operations/${id}`, { method: 'DELETE' })

  if (!response.ok) {
    throw new Error(await getErrorMessage(response))
  }
}

export function listZones(operationId: number, signal?: AbortSignal): Promise<ZoneDto[]> {
  return requestJson<ZoneDto[]>(`/api/operations/${operationId}/zones`, { signal })
}

export function listZoneImages(
  operationId: number,
  zoneId: number,
  page: number,
  pageSize: number,
  signal?: AbortSignal,
): Promise<ZoneImagesPageDto> {
  const query = new URLSearchParams({
    page: String(page),
    pageSize: String(pageSize),
  })
  return requestJson<ZoneImagesPageDto>(
    `/api/operations/${operationId}/zones/${zoneId}/images?${query}`,
    { signal },
  )
}

export function getZoneImageContentUrl(
  operationId: number,
  zoneId: number,
  imageId: number,
): string {
  return `/api/operations/${operationId}/zones/${zoneId}/images/${imageId}/content`
}

export function createZone(operationId: number, zone: ZoneRequest): Promise<ZoneDto> {
  return requestJson<ZoneDto>(`/api/operations/${operationId}/zones`, {
    method: 'POST',
    body: JSON.stringify(zone),
  })
}

export function updateZone(
  operationId: number,
  zoneId: number,
  zone: ZoneRequest,
): Promise<ZoneDto> {
  return requestJson<ZoneDto>(
    `/api/operations/${operationId}/zones/${zoneId}`,
    {
      method: 'PUT',
      body: JSON.stringify(zone),
    },
  )
}

export async function deleteZone(operationId: number, zoneId: number): Promise<void> {
  const response = await fetch(
    `/api/operations/${operationId}/zones/${zoneId}`,
    { method: 'DELETE' },
  )

  if (!response.ok) {
    throw new Error(await getErrorMessage(response))
  }
}

export function listLots(operationId: number, signal?: AbortSignal): Promise<LotDto[]> {
  return requestJson<LotDto[]>(`/api/operations/${operationId}/lots`, { signal })
}

export function listDeletedLots(
  operationId: number,
  signal?: AbortSignal,
): Promise<LotDto[]> {
  return requestJson<LotDto[]>(
    `/api/operations/${operationId}/lots/deleted`,
    { signal },
  )
}

export function createLot(operationId: number, lot: LotRequest): Promise<LotDto> {
  return requestJson<LotDto>(`/api/operations/${operationId}/lots`, {
    method: 'POST',
    body: JSON.stringify(lot),
  })
}

export function updateLot(
  operationId: number,
  lotId: number,
  lot: LotRequest,
): Promise<LotDto> {
  return requestJson<LotDto>(`/api/operations/${operationId}/lots/${lotId}`, {
    method: 'PUT',
    body: JSON.stringify(lot),
  })
}

export async function deleteLot(operationId: number, lotId: number): Promise<void> {
  const response = await fetch(
    `/api/operations/${operationId}/lots/${lotId}`,
    { method: 'DELETE' },
  )
  if (!response.ok) {
    throw new Error(await getErrorMessage(response))
  }
}

export function restoreLot(operationId: number, lotId: number): Promise<LotDto> {
  return requestJson<LotDto>(
    `/api/operations/${operationId}/lots/${lotId}/restore`,
    { method: 'POST' },
  )
}

export function listLotImageSelections(
  operationId: number,
  lotId: number,
  signal?: AbortSignal,
): Promise<LotImageSelectionDto[]> {
  return requestJson<LotImageSelectionDto[]>(
    `/api/operations/${operationId}/lots/${lotId}/images`,
    { signal },
  )
}

export function setLotImageSelection(
  operationId: number,
  lotId: number,
  imageId: number,
  state: 'ManualIncluded' | 'ManualExcluded',
): Promise<LotImageSelectionDto> {
  return requestJson<LotImageSelectionDto>(
    `/api/operations/${operationId}/lots/${lotId}/images/${imageId}/selection`,
    { method: 'PUT', body: JSON.stringify({ state }) },
  )
}
