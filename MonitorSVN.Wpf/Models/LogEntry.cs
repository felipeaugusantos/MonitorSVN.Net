using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace MonitorSVN.Models;

/// <summary>Situacao de uma versao no fluxo de geracao (equivale ao STATUS N/I/G/A/E do app Delphi).</summary>
public enum BuildStatus
{
    Pending,     // N - aguardando disparo
    Ignored,     // I - substituida por um commit mais novo da mesma versao
    Generated,   // G - geracao concluida
    InProgress,  // A - build disparado no Jenkins
    Error        // E - geracao com erro
}

public sealed class LogEntry : INotifyPropertyChanged
{
    private BuildStatus _status;
    private string? _errorDetail;
    private bool _isChild;
    private bool _hasChildren;
    private bool _isExpanded;
    private int _childCount;

    public string Revision { get; set; } = "";
    public string Author { get; set; } = "";
    public string Version { get; set; } = "";
    public DateTime Timestamp { get; set; }

    /// <summary>O aviso de erro / de build demorado desta linha já foi dado (não repete ao reabrir o app).</summary>
    public bool AlertedError { get; set; }
    public bool AlertedSlow { get; set; }
    public bool AlertedDone { get; set; }

    /// <summary>
    /// Data (UTC) de um erro.txt / concluido.txt velho que nao pode ser apagado (arquivo em uso) antes do disparo.
    /// Enquanto o arquivo tiver essa mesma data, ele e de um build anterior e nao conta como resultado deste.
    /// </summary>
    public DateTime? StaleErrorStamp { get; set; }
    public DateTime? StaleDoneStamp { get; set; }

    /// <summary>Item do build na fila do Jenkins (resposta do disparo). Serve para achar o numero do build.</summary>
    public long? QueueItemId { get; set; }

    /// <summary>Numero do build no Jenkins, descoberto depois que ele saiu da fila.</summary>
    public int? BuildNumber { get; set; }

    /// <summary>O fechamento automatico desta linha ja foi tentado (nao repete ao reabrir o app).</summary>
    public bool AutoClosed { get; set; }

    /// <summary>Quando o build foi disparado no Jenkins. Nulo se ainda não foi disparado.</summary>
    public DateTime? StartedAt { get; set; }

    private string _closingText = "";
    private string _nextStep = "";
    private DateTime? _detectedAt;
    private bool _isNew;

    /// <summary>Proximo passo sugerido da linha (Fechar, Copiar, Reprocessar ou vazio). Nao e gravado.</summary>
    [JsonIgnore]
    public string NextStep
    {
        get => _nextStep;
        set { if (_nextStep == value) return; _nextStep = value; OnChanged(); OnChanged(nameof(HasOtherStep)); }
    }

    /// <summary>Ha um proximo passo diferente de Fechar (que tem botao proprio): Copiar ou Reprocessar.</summary>
    [JsonIgnore] public bool HasOtherStep => _nextStep.Length > 0 && _nextStep != MonitorSVN.Services.MonitorView.StepClose;

    /// <summary>Quando esta sessao viu a linha pela primeira vez (nulo = ja existia ao abrir). Nao e gravado.</summary>
    [JsonIgnore]
    public DateTime? DetectedAt
    {
        get => _detectedAt;
        set { _detectedAt = value; }
    }

    /// <summary>Linha detectada ha poucos minutos: aparece em destaque (some sozinha).</summary>
    [JsonIgnore]
    public bool IsNew
    {
        get => _isNew;
        set { if (_isNew == value) return; _isNew = value; OnChanged(); }
    }

    /// <summary>Situacao do fechamento da versao (coluna Fechamento). Nao e gravada: vem do ClosingService.</summary>
    [JsonIgnore]
    public string ClosingText
    {
        get => _closingText;
        set { if (_closingText == value) return; _closingText = value; OnChanged(); }
    }

    private MonitorSVN.Services.FolderState _localState;
    private MonitorSVN.Services.FolderState _cloudState;

    /// <summary>Situacao da pasta Local da versao (coluna Pastas). Nao e gravada.</summary>
    [JsonIgnore]
    public MonitorSVN.Services.FolderState LocalState
    {
        get => _localState;
        set { if (_localState == value) return; _localState = value; OnChanged(); OnChanged(nameof(LocalClosed)); OnChanged(nameof(LocalOpen)); OnChanged(nameof(FoldersTip)); }
    }

    [JsonIgnore]
    public MonitorSVN.Services.FolderState CloudState
    {
        get => _cloudState;
        set { if (_cloudState == value) return; _cloudState = value; OnChanged(); OnChanged(nameof(CloudClosed)); OnChanged(nameof(CloudOpen)); OnChanged(nameof(FoldersTip)); }
    }

    [JsonIgnore] public bool LocalClosed => _localState == MonitorSVN.Services.FolderState.Closed;
    [JsonIgnore] public bool CloudClosed => _cloudState == MonitorSVN.Services.FolderState.Closed;
    [JsonIgnore] public bool LocalOpen => _localState == MonitorSVN.Services.FolderState.Open;
    [JsonIgnore] public bool CloudOpen => _cloudState == MonitorSVN.Services.FolderState.Open;

    private MonitorSVN.Services.DestinationInfo _localDest = MonitorSVN.Services.DestinationInfo.None;
    private MonitorSVN.Services.DestinationInfo _cloudDest = MonitorSVN.Services.DestinationInfo.None;

    /// <summary>Onde a versao Local vai ser copiada (coluna Destino); vazio enquanto nao esta pronta para copiar. Nao e gravado.</summary>
    [JsonIgnore]
    public MonitorSVN.Services.DestinationInfo LocalDest
    {
        get => _localDest;
        set { if (_localDest == value) return; _localDest = value; OnChanged(); }
    }

    [JsonIgnore]
    public MonitorSVN.Services.DestinationInfo CloudDest
    {
        get => _cloudDest;
        set { if (_cloudDest == value) return; _cloudDest = value; OnChanged(); }
    }

    private string _pendingDdlTip = "";
    private int _pendingDdlReq;

    /// <summary>Texto (dica) dos reqs desta versao com script DDL ainda nao aplicado; vazio = nada pendente. Nao e gravado.</summary>
    [JsonIgnore]
    public string PendingDdlTip
    {
        get => _pendingDdlTip;
        set { if (_pendingDdlTip == value) return; _pendingDdlTip = value; OnChanged(); OnChanged(nameof(HasPendingDdl)); }
    }

    /// <summary>Primeiro req pendente (o clique no "!" abre a Conferencia de DDL nele).</summary>
    [JsonIgnore]
    public int PendingDdlReq
    {
        get => _pendingDdlReq;
        set { if (_pendingDdlReq == value) return; _pendingDdlReq = value; OnChanged(); }
    }

    [JsonIgnore] public bool HasPendingDdl => _pendingDdlTip.Length > 0;

    private bool _pendingDdlInherited;

    /// <summary>true = o "!" desta linha-pai vem de outra revisao do grupo (esta revisao em si nao tem script pendente).</summary>
    [JsonIgnore]
    public bool PendingDdlInherited
    {
        get => _pendingDdlInherited;
        set { if (_pendingDdlInherited == value) return; _pendingDdlInherited = value; OnChanged(); }
    }

    private bool _canCloseLocal;
    private bool _canCloseCloud;

    /// <summary>Botao "Fechar Local" habilitado: versao gerada, pasta com os arquivos e nenhum fechamento rodando. Nao e gravado.</summary>
    [JsonIgnore]
    public bool CanCloseLocal
    {
        get => _canCloseLocal;
        set { if (_canCloseLocal == value) return; _canCloseLocal = value; OnChanged(); OnChanged(nameof(CanClose)); }
    }

    private bool _canCleanLocal;
    private bool _canCleanCloud;

    /// <summary>Botao "Limpar Local" habilitado: a pasta existe, tem algo alem da comandosCMD e nada a usa agora. Nao e gravado.</summary>
    [JsonIgnore]
    public bool CanCleanLocal
    {
        get => _canCleanLocal;
        set { if (_canCleanLocal == value) return; _canCleanLocal = value; OnChanged(); }
    }

    /// <summary>Idem para o botao "Limpar Cloud".</summary>
    [JsonIgnore]
    public bool CanCleanCloud
    {
        get => _canCleanCloud;
        set { if (_canCleanCloud == value) return; _canCleanCloud = value; OnChanged(); }
    }

    /// <summary>Idem para o botao "Fechar Cloud".</summary>
    [JsonIgnore]
    public bool CanCloseCloud
    {
        get => _canCloseCloud;
        set { if (_canCloseCloud == value) return; _canCloseCloud = value; OnChanged(); OnChanged(nameof(CanClose)); }
    }

    [JsonIgnore]
    public string FoldersTip =>
        $"Local: {MonitorSVN.Services.VersionFolders.StateText(_localState)}{Environment.NewLine}" +
        $"Cloud: {MonitorSVN.Services.VersionFolders.StateText(_cloudState)}{Environment.NewLine}Clique em Local ou Cloud para abrir a pasta.";

    private string _zipHint = "";

    /// <summary>Aviso de "menos ZIPs que o normal" para esta versao (vazio = sem alerta). Nao e gravado.</summary>
    [JsonIgnore]
    public string ZipHint
    {
        get => _zipHint;
        set
        {
            if (_zipHint == value) return;
            _zipHint = value;
            OnChanged();
            OnChanged(nameof(ZipBelowMax));
            OnChanged(nameof(ToolTipText));
        }
    }

    [JsonIgnore] public bool ZipBelowMax => _zipHint.Length > 0;

    /// <summary>Coluna Commit: dia e hora do commit (24/12 11:36).</summary>
    [JsonIgnore] public string CommitText => Timestamp.ToString("dd/MM HH:mm");

    /// <summary>Coluna Geração: início → término e duração.</summary>
    [JsonIgnore] public string GenerationText => MonitorSVN.Services.ListFilter.Generation(StartedAt, FinishedAt, _status);

    /// <summary>Ha algo para fechar (Local ou Cloud): mostra o atalho "Fechar" da linha.</summary>
    [JsonIgnore] public bool CanClose => _canCloseLocal || _canCloseCloud;

    [JsonIgnore] public string StartedText => StartedAt is { } t ? t.ToString("HH:mm") : "—";

    /// <summary>Quando a geração terminou (Gerado ou Erro). Nulo enquanto não terminou.</summary>
    public DateTime? FinishedAt { get; set; }

    [JsonIgnore] public string FinishedText => FinishedAt is { } t ? t.ToString("HH:mm") : "—";

    /// <summary>Removido da lista pelo usuario. Fica guardado (oculto) para o commit nao ser recriado na proxima varredura.</summary>
    public bool Dismissed { get; set; }

    public BuildStatus Status
    {
        get => _status;
        set
        {
            if (_status == value) return;
            _status = value;
            OnChanged();
            OnChanged(nameof(StatusText));
            OnChanged(nameof(GenerationText));
            OnChanged(nameof(ToolTipText));
        }
    }

    private LogEntry? _resolvedBy;

    /// <summary>Revisao mais nova da mesma versao que gerou com sucesso depois deste erro. Calculada, nao gravada.</summary>
    [JsonIgnore]
    public LogEntry? ResolvedBy
    {
        get => _resolvedBy;
        set
        {
            if (ReferenceEquals(_resolvedBy, value)) return;
            _resolvedBy = value;
            OnChanged();
            OnChanged(nameof(IsResolvedError));
            OnChanged(nameof(ResolvedRevText));
            OnChanged(nameof(ToolTipText));
        }
    }

    [JsonIgnore] public bool IsResolvedError => Status == BuildStatus.Error && _resolvedBy is not null;
    [JsonIgnore] public string ResolvedRevText => _resolvedBy is null ? "" : " · r" + _resolvedBy.Revision;

    private string? _suspect;

    /// <summary>Provável responsável pelo erro ("autor (Rev n)"). Nulo = ainda não pesquisado; vazio = pesquisado sem resultado.</summary>
    public string? Suspect
    {
        get => _suspect;
        set
        {
            if (_suspect == value) return;
            _suspect = value;
            OnChanged();
            OnChanged(nameof(ToolTipText));
        }
    }

    public string? ErrorDetail
    {
        get => _errorDetail;
        set
        {
            if (_errorDetail == value) return;
            _errorDetail = value;
            OnChanged();
            OnChanged(nameof(ToolTipText));
        }
    }

    /// <summary>true quando ha um commit mais antigo da mesma versao no mesmo dia (linha exibida recuada).</summary>
    [JsonIgnore]
    public bool IsChild
    {
        get => _isChild;
        set
        {
            if (_isChild == value) return;
            _isChild = value;
            OnChanged();
            OnChanged(nameof(RevisionText));
        }
    }

    /// <summary>Linha principal de um grupo com outros commits da mesma versao abaixo dela.</summary>
    [JsonIgnore]
    public bool HasChildren
    {
        get => _hasChildren;
        set { if (_hasChildren == value) return; _hasChildren = value; OnChanged(); }
    }

    [JsonIgnore]
    public int ChildCount
    {
        get => _childCount;
        set { if (_childCount == value) return; _childCount = value; OnChanged(); OnChanged(nameof(ChildCountText)); }
    }

    [JsonIgnore]
    public bool IsExpanded
    {
        get => _isExpanded;
        set { if (_isExpanded == value) return; _isExpanded = value; OnChanged(); OnChanged(nameof(ToggleGlyph)); }
    }

    // Segoe MDL2: ChevronDown (expandido) / ChevronRight (recolhido)
    [JsonIgnore] public string ToggleGlyph => IsExpanded ? "" : "";

    [JsonIgnore] public string ChildCountText => "+" + ChildCount;

    [JsonIgnore] public string RevisionText => (IsChild ? "↳ " : "") + "Rev: " + Revision;

    [JsonIgnore] public bool IsPast => Timestamp.Date < DateTime.Today;

    [JsonIgnore] public long RevisionNumber => long.TryParse(Revision, out var n) ? n : 0;

    [JsonIgnore]
    public string StatusText => Status switch
    {
        BuildStatus.Pending => "Pendente",
        BuildStatus.Ignored => "Ignorado (existe commit mais novo desta versao)",
        BuildStatus.Generated => "Gerado",
        BuildStatus.InProgress => "Em andamento",
        BuildStatus.Error => "Erro",
        _ => ""
    };

    [JsonIgnore]
    public string ToolTipText
    {
        get
        {
            var text = string.IsNullOrWhiteSpace(ErrorDetail) ? StatusText : StatusText + Environment.NewLine + ErrorDetail;
            if (Status == BuildStatus.Error && !string.IsNullOrWhiteSpace(Suspect))
                text += Environment.NewLine + Environment.NewLine + "Provável responsável: " + Suspect;
            if (IsResolvedError) text += Environment.NewLine + Environment.NewLine + $"Resolvido pela revisão r{_resolvedBy!.Revision}.";
            if (ZipBelowMax) text += Environment.NewLine + Environment.NewLine + ZipHint;
            return text;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
