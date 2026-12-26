# Pulvez

Aplicação local para organizar operações, zonas, talhões e fotografias de drones. A importação de JPG/JPEG registra referências locais e extrai data de captura e coordenadas GPS com ExifTool quando disponíveis. O backend acessa os arquivos originais sem armazenar seus bytes no SQLite.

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
        ExifToolOptions.cs
      Endpoints/
        DesktopImageSelectionEndpoints.cs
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
        IExifMetadataReader.cs
        ExifToolMetadataReader.cs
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
desktop/
  Pulvez.Desktop.slnx
  src/Pulvez.Desktop/
```

As entidades `Operation`, `Zone`, `Lot` e `Image` são persistidas pelo Entity Framework Core no SQLite. `Image` já contém nome e caminho do arquivo, tamanho, data de captura opcional, latitude/longitude opcionais, data de importação e status de metadados. A extensão pode ser derivada de `FileName`, portanto não há uma coluna duplicada. Os arquivos são referências externas ao banco: a importação mantém os originais nos locais existentes e processa metadados em lotes limitados, sem carregar imagens inteiras na memória. O status atual é `Pending`, `Extracted` ou `Failed`.

O gerenciamento de operações está disponível por `GET /api/operations`, `GET /api/operations/{id}`, `POST /api/operations`, `PUT /api/operations/{id}` e `DELETE /api/operations/{id}`. Dentro de uma operação, zonas podem ser listadas, consultadas, criadas, editadas e excluídas por `GET /api/operations/{operationId}/zones`, `GET /api/operations/{operationId}/zones/{zoneId}`, `POST /api/operations/{operationId}/zones`, `PUT /api/operations/{operationId}/zones/{zoneId}` e `DELETE /api/operations/{operationId}/zones/{zoneId}`. Os endpoints usam DTOs, validam nomes e restringem cada zona à operação indicada. A API retorna HTTP 409 ao tentar excluir uma zona que ainda tenha talhões ou imagens vinculadas. A exclusão de uma operação remove, em uma transação, associações, imagens, talhões, zonas e operação. As FKs compostas permanecem restritivas.

Talhões continuam organizados por operação e zona, com exclusão lógica, lixeira e restauração. As seleções de imagens mantêm estados automático, inclusão manual ou exclusão manual. A coluna `BoundaryGeoJson` e os dados já armazenados nela são preservados, mas o editor de mapas, os endpoints de mapas/tiles e a edição de polígonos pela interface foram removidos nesta fase. As migrations existentes também foram mantidas; a limpeza não altera o esquema nem os dados do SQLite.

### Importação local de fotografias

Na tela da operação, **Importar fotografias** aceita JPG/JPEG selecionados por pasta ou por arquivos múltiplos e transmite progresso NDJSON com as contagens de encontrados, importados, duplicados e com erro. No desktop Windows, `FolderBrowserDialog` e `OpenFileDialog` fazem a seleção; os caminhos vão diretamente do processo WinForms para a API local, autenticados com um token temporário que não é exposto ao React. A interface recebe somente um identificador de seleção de uso único e os nomes dos arquivos. Selecionar uma pasta considera somente arquivos diretamente nela, sem percorrer subpastas. A API valida existência, leitura, extensão e conteúdo JPEG antes de registrar referências e metadados. Os arquivos originais não são movidos, renomeados ou copiados; a seleção de zona é opcional e precisa pertencer à operação.

O backend processa EXIF em lotes de até 16 arquivos com o ExifTool, usando argumentos de processo sem shell. `DateTimeOriginal` é preferido e `CreateDate` é usado como alternativa; latitude e longitude GPS permanecem nulas se ausentes. Um erro do ExifTool mantém o registro da fotografia com status `Failed`, sem interromper o restante do lote. No Windows publicado, a API prefere `exiftool.exe` junto ao executável e inclui a pasta auxiliar `exiftool_files`; no Linux, o padrão continua sendo `exiftool` resolvido pelo `PATH`. Um caminho configurado explicitamente continua tendo precedência. O script fixa a versão oficial 13.71 e confere seu SHA-256 antes de empacotar. Os avisos e licenças do pacote ficam em `backend/THIRD-PARTY-NOTICES.txt` e `backend/exiftool_files/`.

```json
{
  "ExifTool": {
    "ExecutablePath": "exiftool",
    "TimeoutSeconds": 30
  }
}
```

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

No modo de desenvolvimento pelo Vite, a seleção nativa não está disponível: o usuário informa o caminho da pasta e a API continua aplicando `ImageImport:AllowedRoots`. Arquivos com extensão não suportada, conteúdo que não tenha assinatura JPEG, duplicidades e falhas de leitura são contabilizados individualmente. No WSL Ubuntu, instale o ExifTool de desenvolvimento com `sudo apt install libimage-exiftool-perl`; confirme que `exiftool` está no `PATH` ou configure `ExecutablePath`.

## Pré-requisitos

- .NET 10 SDK
- Node.js 22 ou superior e npm
- EF Core CLI (`dotnet-ef` 10.0.16), necessário para aplicar migrations
- ExifTool no `PATH` para desenvolvimento local (ou caminho configurado em `ExifTool:ExecutablePath`); a publicação Windows inclui a ferramenta
- No Windows, WebView2 Runtime para executar o aplicativo desktop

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

A galeria e os filtros por data/localização ainda não estão implementados. A importação processa os arquivos sequencialmente em lotes pequenos, enquanto endpoints paginados de imagens e processamento em segundo plano poderão ser desenvolvidos em etapas futuras.

## Aplicativo desktop (Windows 10/11 x64)

O projeto WinForms está separado em `desktop/src/Pulvez.Desktop`. Ele inicia a API como processo filho sem janela de terminal, solicita ao Kestrel uma porta dinâmica em loopback e abre a interface somente depois de `/api/health` responder. Ao fechar, encerra apenas o processo iniciado pelo próprio aplicativo. A ponte WebView2 aceita somente comandos conhecidos de seleção nativa e a navegação permanece restrita à origem local do Pulvez. O backend serve a aplicação React compilada a partir do `wwwroot`; o Vite continua sendo usado somente durante desenvolvimento web.

Para preparar e executar o desktop durante o desenvolvimento no Windows, primeiro compile a interface e o backend:

```powershell
cd frontend
npm install
npm run build
cd ../backend
dotnet build
cd ../desktop
dotnet run --project src/Pulvez.Desktop/Pulvez.Desktop.csproj
```

O modo de desenvolvimento localiza o backend compilado em `backend/src/Pulvez.Api/bin` e usa a pasta do projeto da API como diretório de trabalho. Para uma distribuição futura, publique o backend em uma pasta `backend` ao lado do executável desktop, incluindo os arquivos de configuração e o frontend em `wwwroot`; o instalador e o empacotamento final ainda não fazem parte desta etapa. A execução requer o runtime .NET 10 e o WebView2 Runtime no Windows.

### Gerar publicação de teste Windows x64 a partir do WSL

Com o SDK .NET 10 e Node.js 22+ disponíveis no WSL, execute na raiz do repositório:

```bash
./scripts/publish-windows-x64.sh
```

O script instala as dependências frontend a partir do `package-lock.json`, compila o React em `backend/src/Pulvez.Api/wwwroot` e publica o desktop e a API como `win-x64`, self-contained. Cada execução usa um novo diretório `artifacts/windows-x64-<data-hora>`; a saída inclui `Pulvez.Desktop.exe`, a pasta `backend/` com `Pulvez.Api.exe` e `wwwroot`, além do loader nativo x64 do WebView2. A publicação não usa o Vite durante a execução e não copia `agrovision.db`, backups SQLite ou `appsettings.Local.json` da máquina de desenvolvimento.

Copie **todo o conteúdo** do diretório informado pelo script para uma pasta gravável no Windows. Por exemplo, no WSL:

```bash
mkdir -p /mnt/c/Users/<UsuarioWindows>/Downloads/Pulvez-Teste
cp -a artifacts/windows-x64-<data-hora>/. /mnt/c/Users/<UsuarioWindows>/Downloads/Pulvez-Teste/
```

No PowerShell do Windows:

```powershell
cd "$env:USERPROFILE\Downloads\Pulvez-Teste"
.\Pulvez.Desktop.exe
```

A publicação self-contained dispensa instalar o runtime .NET, mas o **WebView2 Runtime continua sendo um pré-requisito** do Windows; o `WebView2Loader.dll` incluído é apenas o loader, não o runtime do navegador. A publicação contém o ExifTool oficial para Windows x64 e os arquivos auxiliares/licenças, mas a geração cross-target no WSL não comprova que o executável Windows roda: essa validação ainda deve ser feita no Windows. A publicação não executa migrations nem inclui o banco de desenvolvimento: para testar rotas que dependem das tabelas, use um banco de teste isolado já provisionado; não copie o banco real. A geração no WSL valida os arquivos e a arquitetura de saída, mas não comprova execução visual ou funcionamento em Windows, que ainda devem ser testados na máquina alvo.

No backend publicado, o desktop configura o SQLite em `%LOCALAPPDATA%\Pulvez\agrovision.db`, separado da pasta de executáveis e gravável pelo usuário. Em desenvolvimento, `Data Source=agrovision.db` continua relativo ao diretório da API. O endpoint `/api/health` apenas abre a conexão: ele não verifica nem aplica migrations, então um banco recém-criado sem tabelas pode retornar HTTP 500 nas rotas de operações. O backend grava logs diários, incluindo exceções completas, em `%LOCALAPPDATA%\Pulvez\Logs\pulvez-<yyyyMMdd>.log`; respostas HTTP 500 contêm somente uma mensagem genérica.
