# Pulvez

Aplicação local para organizar operações, zonas, talhões e fotografias de drones. A importação inicial de JPG/JPEG já registra referências locais; extração EXIF e galeria ainda não estão implementadas. O backend acessa os arquivos originais sem armazenar seus bytes no SQLite.

## Estrutura

```text
backend/
  Pulvez.sln
  src/
    Pulvez.Api/
      Contracts/
        Operations/
        Zones/
        Lots/
        Images/
      Configuration/
        ImageImportOptions.cs
      Endpoints/
        ImageImportEndpoints.cs
      Data/
        AppDbContext.cs
        Migrations/
      Domain/
        Entities/
          Image.cs
          LotImageSelection.cs
          LotImageSelectionState.cs
          Lot.cs
          MetadataStatus.cs
          Operation.cs
          Zone.cs
      Services/
        OperationDeletionService.cs
        ImageImportService.cs
      Program.cs
      appsettings.json
  tests/
    Pulvez.Api.Tests/
frontend/
  src/
    services/
      api.ts
    App.tsx
    main.tsx
  vite.config.ts
README.md
```

As entidades `Operation`, `Zone`, `Lot` e `Image` são persistidas pelo Entity Framework Core no SQLite. `Image` já contém nome e caminho do arquivo, tamanho, data de captura opcional, latitude/longitude opcionais, data de importação e status de metadados. A extensão pode ser derivada de `FileName`, portanto não há uma coluna duplicada. Os arquivos são referências externas ao banco: a futura importação deverá mantê-los nos locais originais e não carregar seu conteúdo inteiro para a memória. O status atual é `Pending`, `Extracted` ou `Failed`.

O gerenciamento de operações está disponível por `GET /api/operations`, `GET /api/operations/{id}`, `POST /api/operations`, `PUT /api/operations/{id}` e `DELETE /api/operations/{id}`. Dentro de uma operação, zonas podem ser listadas, consultadas, criadas, editadas e excluídas por `GET /api/operations/{operationId}/zones`, `GET /api/operations/{operationId}/zones/{zoneId}`, `POST /api/operations/{operationId}/zones`, `PUT /api/operations/{operationId}/zones/{zoneId}` e `DELETE /api/operations/{operationId}/zones/{zoneId}`. Os endpoints usam DTOs, validam nomes e restringem cada zona à operação indicada. A API retorna HTTP 409 ao tentar excluir uma zona que ainda tenha talhões ou imagens vinculadas. A exclusão de uma operação remove, em uma transação, associações, imagens, talhões, zonas e operação. As FKs compostas permanecem restritivas.

Talhões continuam organizados por operação e zona, com exclusão lógica, lixeira e restauração. As seleções de imagens mantêm estados automático, inclusão manual ou exclusão manual. A coluna `BoundaryGeoJson` e os dados já armazenados nela são preservados, mas o editor de mapas, os endpoints de mapas/tiles e a edição de polígonos pela interface foram removidos nesta fase. As migrations existentes também foram mantidas; a limpeza não altera o esquema nem os dados do SQLite.

### Importação local de fotografias

Na tela da operação, **Importar fotografias** registra os arquivos JPG/JPEG encontrados diretamente na pasta informada (não percorre subpastas) por `POST /api/operations/{operationId}/images/import`. O endpoint transmite progresso NDJSON com as contagens de arquivos encontrados, importados, duplicados e com erro. A interface envia somente o caminho; o backend valida que a pasta esteja dentro de uma raiz autorizada, lê os arquivos em fluxo e grava somente referências e metadados no SQLite. Os originais não são movidos nem copiados. A seleção de zona é opcional e precisa pertencer à operação.

Por padrão, a pasta Imagens do usuário é autorizada. Para permitir outras pastas, configure raízes absolutas em `backend/src/Pulvez.Api/appsettings.Local.json`:

```json
{
  "ImageImport": {
    "AllowedRoots": [
      "C:\\Users\\SeuUsuario\\Pictures",
      "D:\\FotosDrone"
    ]
  }
}
```

A aplicação web não recebe o caminho absoluto de um seletor de pastas do navegador; por isso, o usuário informa o caminho local e a API aplica a lista de permissões. Arquivos com extensão não suportada, conteúdo que não tenha assinatura JPEG, duplicidades e falhas de leitura são contabilizados individualmente. Nesta etapa, data de captura e coordenadas permanecem nulas e o status fica `Pending`; a leitura EXIF será implementada separadamente.

## Pré-requisitos

- .NET 10 SDK
- Node.js 22 ou superior e npm
- EF Core CLI (`dotnet-ef` 10.0.16), necessário para aplicar migrations

## Executar localmente no Windows

No primeiro uso, instale o EF Core CLI caso ainda não esteja disponível:

```powershell
dotnet tool install --global dotnet-ef --version 10.0.16
```

Prepare o banco de dados a partir da pasta do backend:

```powershell
cd backend/src/Pulvez.Api
dotnet ef database update
```

Na primeira execução, abra um terminal na raiz do projeto e instale as dependências do frontend:

```powershell
cd frontend
npm install
```

Inicie a API em um terminal PowerShell:

```powershell
cd backend/src/Pulvez.Api
dotnet run --urls http://localhost:5080
```

Inicie o frontend em outro terminal, a partir da raiz do projeto:

```powershell
cd frontend
npm run dev
```

Abra a URL exibida pelo Vite (normalmente `http://localhost:5173`). O proxy de desenvolvimento encaminha as chamadas `/api` para `http://localhost:5080`.

## Validar a instalação

- Se a API estiver indisponível, a interface informa que não conseguiu carregar as operações e oferece nova tentativa.
- Na interface, crie, edite e exclua operações; abra uma operação para gerenciar zonas e talhões, incluindo a lixeira e restauração de talhões.
- Acesse `http://localhost:5080/api/health`; a resposta esperada é `{"status":"ok","database":"connected"}`.
- Para validar a compilação do frontend, execute `npm run build` dentro de `frontend`.
- Para validar o backend, execute `dotnet build` dentro de `backend`.
- Para executar os testes do backend, execute `dotnet test Pulvez.sln` dentro de `backend`.

O sistema ainda não implementa importação de imagens, extração EXIF, galeria ou filtros por data/localização. O modelo e o status de metadados existentes podem ser aproveitados nas próximas etapas; endpoints paginados de imagens e processamento em segundo plano ainda precisarão ser implementados para suportar milhares de arquivos.
