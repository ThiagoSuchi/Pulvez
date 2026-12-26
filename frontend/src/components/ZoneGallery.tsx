import { useEffect, useState } from 'react'
import {
  getZoneImageContentUrl,
  listZoneImages,
  type ZoneDto,
  type ZoneImageDto,
  type ZoneImagesPageDto,
} from '../services/api'

const PAGE_SIZE = 24

type ZoneGalleryProps = {
  operationId: number
  zone: ZoneDto
}

function getUserError(error: unknown): string {
  if (error instanceof TypeError) {
    return 'Não foi possível conectar à API. Verifique se ela está em execução e tente novamente.'
  }

  return error instanceof Error
    ? error.message
    : 'Não foi possível carregar as fotografias.'
}

function formatDate(value: string): string {
  return new Intl.DateTimeFormat('pt-BR', {
    dateStyle: 'medium',
    timeStyle: 'short',
  }).format(new Date(value))
}

function ZoneGallery({ operationId, zone }: ZoneGalleryProps) {
  const [page, setPage] = useState(1)
  const [pageData, setPageData] = useState<ZoneImagesPageDto | null>(null)
  const [isLoading, setIsLoading] = useState(true)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [reloadKey, setReloadKey] = useState(0)
  const [selectedImage, setSelectedImage] = useState<ZoneImageDto | null>(null)
  const [failedImageIds, setFailedImageIds] = useState<number[]>([])

  useEffect(() => {
    const controller = new AbortController()

    listZoneImages(operationId, zone.id, page, PAGE_SIZE, controller.signal)
      .then((result) => {
        setPageData(result)
        setFailedImageIds([])
      })
      .catch((error: unknown) => {
        if (!controller.signal.aborted) {
          setLoadError(getUserError(error))
        }
      })
      .finally(() => {
        if (!controller.signal.aborted) setIsLoading(false)
      })

    return () => controller.abort()
  }, [operationId, zone.id, page, reloadKey])

  useEffect(() => {
    if (!selectedImage) return

    function closeOnEscape(event: KeyboardEvent) {
      if (event.key === 'Escape') setSelectedImage(null)
    }

    window.addEventListener('keydown', closeOnEscape)
    return () => window.removeEventListener('keydown', closeOnEscape)
  }, [selectedImage])

  function markImageAsFailed(imageId: number) {
    setFailedImageIds((current) =>
      current.includes(imageId) ? current : [...current, imageId],
    )
  }

  function retryLoading() {
    setIsLoading(true)
    setLoadError(null)
    setReloadKey((value) => value + 1)
  }

  function changePage(nextPage: number) {
    setIsLoading(true)
    setSelectedImage(null)
    setPage(nextPage)
  }

  const images = pageData?.items ?? []
  const pageCount = Math.max(1, Math.ceil((pageData?.totalCount ?? 0) / PAGE_SIZE))

  return (
    <>
      <section className="zone-gallery" aria-labelledby="zone-gallery-title">
        <div className="zone-gallery-heading">
          <div>
            <h2 id="zone-gallery-title">Fotografias</h2>
            <p>
              {pageData
                ? `${pageData.totalCount} ${pageData.totalCount === 1 ? 'fotografia' : 'fotografias'} nesta zona`
                : 'Fotografias importadas nesta zona'}
            </p>
          </div>
        </div>

        {isLoading && (
          <div className="loading-state" role="status">
            <span className="loading-spinner" />
            <span>Carregando fotografias...</span>
          </div>
        )}

        {!isLoading && loadError && (
          <div className="state-message state-error" role="alert">
            <div className="state-icon" aria-hidden="true">!</div>
            <h3>Não foi possível carregar as fotografias</h3>
            <p>{loadError}</p>
            <button className="button button-secondary" onClick={retryLoading}>
              Tentar novamente
            </button>
          </div>
        )}

        {!isLoading && !loadError && images.length === 0 && (
          <div className="state-message empty-state">
            <div className="empty-illustration" aria-hidden="true">
              <svg viewBox="0 0 64 64" fill="none">
                <rect
                  x="8"
                  y="12"
                  width="48"
                  height="40"
                  rx="5"
                  stroke="currentColor"
                  strokeWidth="2"
                />
                <circle cx="23" cy="26" r="4" stroke="currentColor" strokeWidth="2" />
                <path
                  d="m11 46 14-13 9 8 7-6 12 12"
                  stroke="currentColor"
                  strokeWidth="2"
                  strokeLinejoin="round"
                />
              </svg>
            </div>
            <h3>Nenhuma fotografia nesta zona</h3>
            <p>As fotografias importadas e associadas a esta zona aparecerão aqui.</p>
          </div>
        )}

        {!isLoading && !loadError && images.length > 0 && (
          <>
            <div className="photo-grid">
              {images.map((image) => {
                const imageUrl = getZoneImageContentUrl(operationId, zone.id, image.id)
                const imageFailed = failedImageIds.includes(image.id)
                const hasGps = image.latitude !== null && image.longitude !== null

                return (
                  <article className="photo-card" key={image.id}>
                    <button
                      className="photo-preview-button"
                      onClick={() => setSelectedImage(image)}
                      aria-label={`Ampliar ${image.fileName}`}
                    >
                      {imageFailed ? (
                        <span className="photo-unavailable" role="img" aria-label="Prévia indisponível">
                          Prévia indisponível
                        </span>
                      ) : (
                        <img
                          className="photo-preview"
                          src={imageUrl}
                          alt=""
                          loading="lazy"
                          decoding="async"
                          onError={() => markImageAsFailed(image.id)}
                        />
                      )}
                      <span className="photo-expand-hint">Ampliar</span>
                    </button>
                    <div className="photo-card-details">
                      <h3 title={image.fileName}>{image.fileName}</h3>
                      <div className="photo-card-meta">
                        {image.capturedAt ? (
                          <time dateTime={image.capturedAt}>{formatDate(image.capturedAt)}</time>
                        ) : (
                          <span>Data não informada</span>
                        )}
                        {!hasGps && <span className="photo-no-gps">Sem GPS</span>}
                      </div>
                    </div>
                  </article>
                )
              })}
            </div>

            <nav className="gallery-pagination" aria-label="Paginação da galeria">
              <button
                className="button button-secondary"
                onClick={() => changePage(Math.max(1, page - 1))}
                disabled={page <= 1}
              >
                Anterior
              </button>
              <span aria-live="polite">
                Página {page} de {pageCount}
              </span>
              <button
                className="button button-secondary"
                onClick={() => changePage(Math.min(pageCount, page + 1))}
                disabled={page >= pageCount}
              >
                Próxima
              </button>
            </nav>
          </>
        )}
      </section>

      {selectedImage && (
        <div
          className="photo-lightbox-backdrop"
          onClick={(event) => {
            if (event.target === event.currentTarget) setSelectedImage(null)
          }}
        >
          <section
            className="photo-lightbox"
            role="dialog"
            aria-modal="true"
            aria-labelledby="photo-lightbox-title"
          >
            <div className="photo-lightbox-heading">
              <div>
                <p className="eyebrow">{zone.name}</p>
                <h2 id="photo-lightbox-title">{selectedImage.fileName}</h2>
              </div>
              <button
                className="dialog-close"
                onClick={() => setSelectedImage(null)}
                aria-label="Fechar visualização"
              >
                ×
              </button>
            </div>
            <div className="photo-lightbox-content">
              {failedImageIds.includes(selectedImage.id) ? (
                <div className="photo-lightbox-unavailable" role="status">
                  Não foi possível carregar o arquivo original.
                </div>
              ) : (
                <img
                  src={getZoneImageContentUrl(operationId, zone.id, selectedImage.id)}
                  alt={selectedImage.fileName}
                  onError={() => markImageAsFailed(selectedImage.id)}
                />
              )}
              <dl className="photo-lightbox-metadata">
                <div>
                  <dt>Data de captura</dt>
                  <dd>
                    {selectedImage.capturedAt
                      ? formatDate(selectedImage.capturedAt)
                      : 'Não informada'}
                  </dd>
                </div>
                {selectedImage.latitude !== null && (
                  <div>
                    <dt>Latitude</dt>
                    <dd>{selectedImage.latitude}</dd>
                  </div>
                )}
                {selectedImage.longitude !== null && (
                  <div>
                    <dt>Longitude</dt>
                    <dd>{selectedImage.longitude}</dd>
                  </div>
                )}
                {selectedImage.latitude === null && selectedImage.longitude === null && (
                  <div>
                    <dt>Coordenadas GPS</dt>
                    <dd>Não disponíveis</dd>
                  </div>
                )}
              </dl>
            </div>
          </section>
        </div>
      )}
    </>
  )
}

export default ZoneGallery
