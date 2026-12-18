using BmwCarDataClient.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using System.Windows;
using System.Windows.Media.Imaging;

namespace BmwCarDataClient
{
    public partial class MainViewModel : ObservableObject
    {
        private BmwOAuthService? _oauthService;
        private BmwRestService? _restService;
        private BmwMqttService? _mqttService;

        [ObservableProperty]
        private string clientId = string.Empty;

        private readonly string _authEndpoint;
        private readonly string _restApiEndpoint;
        private readonly string _mqttBroker;
        private readonly int _mqttPort;
        private readonly string _mqttTopic;

        [ObservableProperty]
        private string portalUrlTemplate = string.Empty;

        private CancellationTokenSource? _mqttCts;

        private string? _deviceCode;
        private string? _codeVerifier;

        [ObservableProperty]
        private string vin;

        [ObservableProperty]
        private BitmapImage? vehicleImage;

        [ObservableProperty]
        private string gcid;

        [ObservableProperty]
        private bool isDeviceFlowStarted;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsStep4Active))]
        private bool isAuthorized;

        [ObservableProperty]
        private bool isStep1Active = true;

        [ObservableProperty]
        private bool isStep2Active = false;

        [ObservableProperty]
        private bool isStep3Active = false;

        public bool IsStep4Active => IsAuthorized;

        [ObservableProperty]
        private bool isFetchingTokens;

        [ObservableProperty]
        private string pollingStatusMessage;

        [ObservableProperty]
        private string tokenStatusMessage;

        [ObservableProperty]
        private string liveStreamJson;

        [ObservableProperty]
        private string liveStreamStatusMessage;

        [ObservableProperty]
        private string userCode;

        [ObservableProperty]
        private string authorizationUrl;

        [ObservableProperty]
        private string verificationUri;

        [ObservableProperty]
        private string getContainersStatusColor = "#666666";

        [ObservableProperty]
        private string getContainersStatusMessage = Loc.T("St_Waiting");

        [ObservableProperty]
        private string containersJson;

        [ObservableProperty]
        private bool isFetchingContainers;

        [ObservableProperty]
        private string getSmartMaintenanceStatusColor = "#666666";

        [ObservableProperty]
        private string getSmartMaintenanceStatusMessage = Loc.T("St_Waiting");

        [ObservableProperty]
        private string smartMaintenanceJson;

        // ---- Readable tyre diagnosis (see TyreFormatter) ----

        /// <summary>Parsed tyre sets; null while SmartMaintenanceJson holds a status/error text.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(TyresStructured), nameof(TyresShowStructured), nameof(TyresShowPlainText), nameof(TyresVisibleSets), nameof(TyresNoData))]
        private List<TyreSetView>? tyreSets;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(TyresShowStructured), nameof(TyresShowPlainText), nameof(TyresNoData))]
        private bool tyresShowRawJson;

        partial void OnSmartMaintenanceJsonChanged(string value) => TyreSets = TyreFormatter.TryParse(value);

        public bool TyresStructured => TyreSets != null;
        public bool TyresShowStructured => TyresStructured && !TyresShowRawJson;
        public bool TyresShowPlainText => !TyresStructured || TyresShowRawJson;
        public List<TyreSetView> TyresVisibleSets => TyreSets?.Where(s => s.HasData).ToList() ?? new();
        public bool TyresNoData => TyresShowStructured && TyresVisibleSets.Count == 0;

        [ObservableProperty]
        private bool isFetchingSmartMaintenance;



        partial void OnUserCodeChanged(string value)
        {
            if (string.IsNullOrEmpty(value) || string.IsNullOrEmpty(PortalUrlTemplate))
            {
                AuthorizationUrl = string.Empty;
                return;
            }
            
            try
            {
                // Dynamically format the regional URL using the template from appsettings
                AuthorizationUrl = string.Format(PortalUrlTemplate, Uri.EscapeDataString(value));
            }
            catch (Exception ex)
            {
                AuthorizationUrl = Loc.T("Msg_RegionalLinkError");
                Log.Error(ex, "Failed to format regional BMW Portal URL.");
            }
        }

        partial void OnVinChanged(string value)
        {
            SaveSettings();
            ResetFlow();
        }

        partial void OnClientIdChanged(string value)
        {
            SaveSettings();
            ResetFlow();
        }

        private void ResetFlow()
        {
            IsStep2Active = false;
            IsStep3Active = false;
        }

        partial void OnPortalUrlTemplateChanged(string value) => SaveSettings();

        private void SaveSettings()
        {
            try
            {
                var settingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "appsettings.json");
                if (!File.Exists(settingsPath)) return;

                var json = File.ReadAllText(settingsPath);
                var node = System.Text.Json.Nodes.JsonNode.Parse(json);
                var bmwNode = node?["BmwCarData"];
                
                if (bmwNode != null)
                {
                    bmwNode["ClientId"] = ClientId?.Trim();
                    bmwNode["Vin"] = Vin?.Trim();
                    bmwNode["PortalUrlTemplate"] = PortalUrlTemplate?.Trim();

                    var options = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
                    File.WriteAllText(settingsPath, node.ToJsonString(options));
                    
                    // Log target file change to verify persistence path
                    Log.Information("AppSettings saved successfully to {Path}", settingsPath);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to persist runtime appsettings changes.");
            }
        }

        [ObservableProperty]
        private string mqttStatusColor = "#FF4444";

        [ObservableProperty]
        private string mqttStatusText = Loc.T("Mqtt_Disconnected");

        [ObservableProperty]
        private string step1StatusColor = "#666666";

        [ObservableProperty]
        private string step1StatusMessage = Loc.T("St_Waiting");

        [ObservableProperty]
        private string step3StatusColor = "#666666";

        [ObservableProperty]
        private string step3StatusMessage = Loc.T("St_Waiting");

        [ObservableProperty]
        private string containerDeploymentStatus;

        [ObservableProperty]
        private string deleteContainersStatus;

        public MainViewModel(IConfiguration configuration)
        {
            var bmwConfig = configuration.GetSection("BmwCarData");
            clientId = bmwConfig["ClientId"] ?? throw new InvalidOperationException("ClientId not found in appsettings.json");
            _authEndpoint = bmwConfig["AuthEndpoint"] ?? throw new InvalidOperationException("AuthEndpoint not found in appsettings.json");
            _restApiEndpoint = bmwConfig["RestApiEndpoint"] ?? "https://api-cardata.bmwgroup.com";
            _mqttBroker = bmwConfig["MqttBroker"] ?? bmwConfig["Broker"] ?? "customer.streaming-cardata.bmwgroup.com";
            _mqttPort = int.TryParse(bmwConfig["MqttPort"] ?? bmwConfig["Port"], out var port) ? port : 9000;
            _mqttTopic = bmwConfig["Topic"] ?? string.Empty;
            portalUrlTemplate = bmwConfig["PortalUrlTemplate"] ?? "https://customer.bmwgroup.com/oneid/#/link?brand=bmw&user_code={0}";

            // Initialize defaults
            vin = bmwConfig["Vin"] ?? string.Empty;
            Gcid = string.Empty;
            IsDeviceFlowStarted = false;
            IsAuthorized = false;
            IsFetchingTokens = false;
            PollingStatusMessage = string.Empty;
            TokenStatusMessage = string.Empty;
            LiveStreamJson = string.Empty;
            LiveStreamStatusMessage = string.Empty;
            UserCode = string.Empty;
            VerificationUri = string.Empty;
            ContainersJson = string.Empty;
            IsFetchingContainers = false;
            SmartMaintenanceJson = string.Empty;
            IsFetchingSmartMaintenance = false;
            ContainerDeploymentStatus = Loc.T("Dep_Ready");

            foreach (var p in Packages) p.OnActiveChanged = OnContainerActiveChanged;

            // Idle texts are plain strings: re-translate them when the language changes,
            // but only while they still show the idle text (never overwrite a real result).
            _idleTexts = new (string, Func<string>, Action<string>)[]
            {
                ("St_Waiting", () => Step1StatusMessage, v => Step1StatusMessage = v),
                ("St_Waiting", () => Step3StatusMessage, v => Step3StatusMessage = v),
                ("St_Waiting", () => GetContainersStatusMessage, v => GetContainersStatusMessage = v),
                ("St_Waiting", () => GetSmartMaintenanceStatusMessage, v => GetSmartMaintenanceStatusMessage = v),
                ("Mqtt_Disconnected", () => MqttStatusText, v => MqttStatusText = v),
                ("Dep_Ready", () => ContainerDeploymentStatus, v => ContainerDeploymentStatus = v),
            };
            _idleShown = _idleTexts.Select(t => t.Get()).ToArray();
            TranslationSource.Instance.PropertyChanged += (_, _) =>
            {
                for (int i = 0; i < _idleTexts.Length; i++)
                {
                    var (key, get, set) = _idleTexts[i];
                    if (get() != _idleShown[i]) continue;
                    _idleShown[i] = Loc.T(key);
                    set(_idleShown[i]);
                }
            };
        }

        private readonly (string Key, Func<string> Get, Action<string> Set)[] _idleTexts;
        private readonly string[] _idleShown;

        private void OnContainerActiveChanged(TelematicsContainerItem item, bool isActive)
        {
            if (isActive) _ = ToggleContainerExecutionAsync(item);
            else item.Data = Loc.T("Pkg_Closed");
        }

        /// <summary>
        /// Initializes services (called after DI resolution).
        /// </summary>
        public void InitializeServices(BmwOAuthService oauthService, BmwRestService restService, BmwMqttService mqttService)
        {
            _oauthService = oauthService ?? throw new ArgumentNullException(nameof(oauthService));
            _restService = restService ?? throw new ArgumentNullException(nameof(restService));
            _mqttService = mqttService ?? throw new ArgumentNullException(nameof(mqttService));

            // Subscribe to DeviceCodeReady event to update UI with user code and verification URI
            _oauthService.DeviceCodeReady += OnDeviceCodeReady;

            _ = LoadAllContainerIdsAsync();
        }

        // ---- Guided tour navigation (handled by MainWindow) ----

        /// <summary>Asks the window to show the page with this tag (e.g. "VehicleInfo").</summary>
        public event Action<string>? NavigateRequested;

        /// <summary>Raised when the login (step 1) has succeeded.</summary>
        public event Action? LoginCompleted;

        [RelayCommand]
        private void GoToStep(string tag) => NavigateRequested?.Invoke(tag);

        /// <summary>True if a valid (or refreshable) BMW token is cached: step 1 can be skipped.</summary>
        public async Task<bool> HasValidSessionAsync()
        {
            if (_oauthService == null || string.IsNullOrWhiteSpace(ClientId)) return false;
            try
            {
                var token = await _oauthService.GetValidTokenAsync(ClientId, _authEndpoint);
                return token != null && !string.IsNullOrEmpty(token.access_token);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Session check failed; staying on the login page.");
                return false;
            }
        }

        /// <summary>
        /// Startup with a valid cached session (step 1 skipped): shows the login as
        /// done on page 1 and loads the vehicle image (from cache when possible).
        /// </summary>
        public async Task OnSessionRestoredAsync()
        {
            var token = await _oauthService!.GetValidTokenAsync(ClientId, _authEndpoint);
            if (token == null || string.IsNullOrEmpty(token.access_token)) return;

            IsAuthorized = true;
            Gcid = token.gcid ?? Gcid;
            var msg = Localization.TranslationSource.Instance["Account_SessionActive"];
            Step1StatusColor = "#00AA00";
            Step1StatusMessage = msg;
            Step3StatusColor = "#00AA00";
            Step3StatusMessage = msg;

            await FetchVehicleImageBackgroundAsync(token.access_token);
        }

        private void OnDeviceCodeReady(object? sender, DeviceCodeEventArgs e)
        {
            // Update UI-bound properties when the device code is ready
            UserCode = e.UserCode;
            VerificationUri = e.VerificationUri;
            PollingStatusMessage = Loc.T("Acc_AuthorizeAt", e.VerificationUri, e.UserCode);
        }

        [RelayCommand]
        private async Task StartDeviceFlowAsync()
        {
            try
            {
                IsDeviceFlowStarted = true;
                Step1StatusColor = "#FFB81C"; // yellow — in progress
                Step1StatusMessage = Loc.T("St_Requesting");
                PollingStatusMessage = Loc.T("Acc_RequestingCodes");

                // Only request device_code and user_code — no polling, no token exchange.
                var result = await _oauthService!.RequestDeviceCodeAsync(ClientId, _authEndpoint);

                if (result != null)
                {
                    // Store device code + PKCE verifier for the manual token request in Step 3
                    _deviceCode = result.DeviceCode;
                    _codeVerifier = result.CodeVerifier;

                    UserCode = result.UserCode;
                    VerificationUri = result.VerificationUri;
                    PollingStatusMessage = Loc.T("Acc_CodesGenerated");

                    Step1StatusColor = "#00AA00"; // green — success
                    Step1StatusMessage = "OK";
                    IsStep2Active = true;
                }
                else
                {
                    PollingStatusMessage = Loc.T("Acc_CodesFailed");
                    Step1StatusColor = "#FF4444"; // red — error
                    Step1StatusMessage = Loc.T("St_Failed");
                    IsDeviceFlowStarted = false;
                }
            }
            catch (HttpRequestException httpEx) when (httpEx.StatusCode == HttpStatusCode.InternalServerError)
            {
                PollingStatusMessage = Loc.T("Acc_Server500");
                Step1StatusColor = "#FF4444";
                Step1StatusMessage = Loc.T("Http_500");
                IsDeviceFlowStarted = false;
            }
            catch (Exception ex)
            {
                PollingStatusMessage = Loc.T("St_ErrorDetail", ex.Message);
                Step1StatusColor = "#FF4444";
                Step1StatusMessage = ex.Message;
                IsDeviceFlowStarted = false;
            }
        }

        [RelayCommand]
        private async Task RequestTokenAsync()
        {
            if (string.IsNullOrEmpty(_deviceCode) || string.IsNullOrEmpty(_codeVerifier))
            {
                TokenStatusMessage = Loc.T("Acc_NoDeviceCode");
                return;
            }

            try
            {
                IsFetchingTokens = true;
                Step3StatusColor = "#FFB81C"; // yellow — in progress
                Step3StatusMessage = Loc.T("St_Requesting");
                TokenStatusMessage = Loc.T("Acc_RequestingToken");

                var token = await _oauthService!.RequestTokenWithDeviceCodeAsync(
                    ClientId, _authEndpoint, _deviceCode, _codeVerifier);

                if (token != null)
                {
                    _oauthService.SaveToken(token);
                    IsAuthorized = true;
                    Gcid = token.gcid ?? string.Empty;
                    TokenStatusMessage = Loc.T("Acc_TokenSuccess");
                    PollingStatusMessage = Loc.T("Acc_DeviceAuthorized");

                    Step3StatusMessage = Loc.T("Acc_TokenOk200");
                    Step3StatusColor = "#00AA00"; // Green

                    // TRIGGER IMMEDIATELY AFTER POSITIVE RESULT
                    await FetchVehicleImageBackgroundAsync(token.access_token);
                    _ = LoadAllContainerIdsAsync();

                    // Guided tour: login done, move on to step 2 after a short pause
                    LoginCompleted?.Invoke();
                    await Task.Delay(1200);
                    NavigateRequested?.Invoke("VehicleInfo");
                }
                else
                {
                    TokenStatusMessage = Loc.T("Acc_Pending");
                    Step3StatusColor = "#FF4444"; // red — error
                    Step3StatusMessage = Loc.T("Acc_PendingShort");
                }
            }
            catch (HttpRequestException httpEx)
            {
                Step3StatusColor = "#FF4444";
                int? statusCode = (int?)httpEx.StatusCode;
                Log.Warning("HTTP Request failed with status code {StatusCode}: {Message}", statusCode, httpEx.Message);
                
                if (httpEx.StatusCode == HttpStatusCode.BadRequest)
                {
                    Step3StatusMessage = Loc.T("Http_400");
                    TokenStatusMessage = Loc.T("Acc_Err400");
                }
                else if (httpEx.StatusCode == HttpStatusCode.Unauthorized)
                {
                    Step3StatusMessage = Loc.T("Http_401");
                    TokenStatusMessage = Loc.T("Acc_Err401");
                }
                else if (httpEx.StatusCode == HttpStatusCode.Forbidden)
                {
                    Step3StatusMessage = Loc.T("Http_403");
                    TokenStatusMessage = Loc.T("Acc_Err403");
                }
                else
                {
                    Step3StatusMessage = Loc.T("Http_Other", statusCode);
                    TokenStatusMessage = Loc.T("St_ErrorDetail", httpEx.Message);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Unexpected error requesting token");
                TokenStatusMessage = Loc.T("St_ErrorDetail", ex.Message);
                Step3StatusColor = "#FF4444";
                Step3StatusMessage = Loc.T("St_Error");
            }
            finally
            {
                IsFetchingTokens = false;
            }
        }

        private async Task FetchVehicleImageBackgroundAsync(string accessToken)
        {
            if (string.IsNullOrEmpty(Vin)) return;

            try
            {
                // 1. Get raw bytes: local cache first (the image never changes,
                //    so it costs a CarData API call only the first time)
                var cachePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Log", $"vehicle_image_{Vin}.bin");
                byte[] imageBytes;
                if (File.Exists(cachePath))
                {
                    imageBytes = await File.ReadAllBytesAsync(cachePath);
                    Log.Information("Immagine veicolo caricata dalla cache locale.");
                }
                else
                {
                    Log.Information("Scaricamento immagine veicolo per VIN: {Vin}", Vin);
                    imageBytes = await _restService!.GetVehicleImageBytesAsync(Vin, accessToken, _restApiEndpoint);
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
                        await File.WriteAllBytesAsync(cachePath, imageBytes);
                    }
                    catch (Exception ex) { Log.Warning(ex, "Impossibile salvare l'immagine in cache."); }
                }

                // 2. Convert to BitmapImage safely on the UI Thread
                Application.Current.Dispatcher.Invoke(() =>
                {
                    var bitmap = new BitmapImage();
                    using (var stream = new MemoryStream(imageBytes))
                    {
                        bitmap.BeginInit();
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = stream;
                        bitmap.EndInit();
                    }
                    bitmap.Freeze(); // Crucial for WPF cross-thread data binding
                    VehicleImage = bitmap;
                });
                
                Log.Information("Immagine veicolo caricata e renderizzata con successo.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Errore nel caricamento dell'immagine del veicolo.");
            }
        }

        [RelayCommand]
        private void OpenBmwPortal()
        {
            if (!string.IsNullOrEmpty(AuthorizationUrl))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = AuthorizationUrl,
                    UseShellExecute = true
                });
                Log.Information("Opened BMW Portal URL: {Url}", AuthorizationUrl);
                IsStep3Active = true;
            }
        }

        private async Task FetchVehicleDataAsync(BmwTokenResponse token)
        {
            try
            {
                IsFetchingTokens = true;
                TokenStatusMessage = Loc.T("Veh_Fetching");

                var success = await _restService!.FetchAndSaveVehicleDataAsync(
                    Vin,
                    token.access_token!,
                    _restApiEndpoint
                );

                if (success)
                {
                    TokenStatusMessage = Loc.T("Veh_Fetched");
                    await StartMqttStreamingAsync(token);
                }
                else
                {
                    TokenStatusMessage = Loc.T("Veh_FetchFailed");
                }
            }
            catch (Exception ex)
            {
                TokenStatusMessage = Loc.T("St_ErrorDetail", ex.Message);
            }
            finally
            {
                IsFetchingTokens = false;
            }
        }

        [RelayCommand]
        private async Task GetContainersAsync()
        {
            var token = await _oauthService!.GetValidTokenAsync(ClientId, _authEndpoint);
            if (token == null || string.IsNullOrEmpty(token.access_token))
            {
                GetContainersStatusMessage = Loc.T("St_Error");
                ContainersJson = Loc.T("Msg_NoToken");
                GetContainersStatusColor = "#FF4444";
                return;
            }

            try
            {
                IsFetchingContainers = true;
                GetContainersStatusColor = "#FFB81C"; // yellow — in progress
                GetContainersStatusMessage = Loc.T("St_Requesting");
                ContainersJson = Loc.T("Cont_Fetching");

                var json = await _restService!.GetContainersAsync(token.access_token, _restApiEndpoint);

                ContainersJson = json;
                UpdateContainerRows(json);
                GetContainersStatusColor = "#00AA00";
                GetContainersStatusMessage = "200 - OK";
            }
            catch (HttpRequestException httpEx)
            {
                GetContainersStatusColor = "#FF4444";
                
                if (httpEx.StatusCode == System.Net.HttpStatusCode.BadRequest)
                {
                    GetContainersStatusMessage = Loc.T("Http_400");
                    ContainersJson = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    GetContainersStatusMessage = Loc.T("Http_401");
                    ContainersJson = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    GetContainersStatusMessage = Loc.T("Http_403");
                    ContainersJson = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    GetContainersStatusMessage = Loc.T("Http_404");
                    ContainersJson = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.InternalServerError)
                {
                    GetContainersStatusMessage = Loc.T("Http_500");
                    ContainersJson = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable)
                {
                    GetContainersStatusMessage = Loc.T("Http_503");
                    ContainersJson = httpEx.Message;
                }
                else
                {
                    GetContainersStatusMessage = Loc.T("Http_Other", (int?)httpEx.StatusCode);
                    ContainersJson = Loc.T("St_ErrorDetail", httpEx.Message);
                }
            }
            catch (Exception ex)
            {
                GetContainersStatusColor = "#FF4444";
                GetContainersStatusMessage = Loc.T("St_Error");
                ContainersJson = Loc.T("St_ErrorDetail", ex.Message);
            }
            finally
            {
                IsFetchingContainers = false;
            }
        }

        [RelayCommand]
        private async Task GetSmartMaintenanceAsync()
        {
            var token = await _oauthService!.GetValidTokenAsync(ClientId, _authEndpoint);
            if (token == null || string.IsNullOrEmpty(token.access_token))
            {
                GetSmartMaintenanceStatusMessage = Loc.T("St_Error");
                SmartMaintenanceJson = Loc.T("Msg_NoToken");
                GetSmartMaintenanceStatusColor = "#FF4444";
                return;
            }

            if (string.IsNullOrEmpty(Vin))
            {
                GetSmartMaintenanceStatusMessage = Loc.T("St_Error");
                SmartMaintenanceJson = Loc.T("Msg_NoVin");
                GetSmartMaintenanceStatusColor = "#FF4444";
                return;
            }

            try
            {
                IsFetchingSmartMaintenance = true;
                GetSmartMaintenanceStatusColor = "#FFB81C"; // yellow — in progress
                GetSmartMaintenanceStatusMessage = Loc.T("St_Requesting");
                SmartMaintenanceJson = Loc.T("SM_Fetching");

                var json = await _restService!.GetSmartMaintenanceTyreDiagnosisAsync(Vin, token.access_token, _restApiEndpoint);

                SmartMaintenanceJson = json;
                GetSmartMaintenanceStatusColor = "#00AA00";
                GetSmartMaintenanceStatusMessage = "200 - OK";
            }
            catch (HttpRequestException httpEx)
            {
                GetSmartMaintenanceStatusColor = "#FF4444";
                
                if (httpEx.StatusCode == System.Net.HttpStatusCode.BadRequest)
                {
                    GetSmartMaintenanceStatusMessage = Loc.T("Http_400");
                    SmartMaintenanceJson = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    GetSmartMaintenanceStatusMessage = Loc.T("Http_401");
                    SmartMaintenanceJson = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    GetSmartMaintenanceStatusMessage = Loc.T("Http_403");
                    SmartMaintenanceJson = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    GetSmartMaintenanceStatusMessage = Loc.T("Http_404");
                    SmartMaintenanceJson = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.InternalServerError)
                {
                    GetSmartMaintenanceStatusMessage = Loc.T("Http_500");
                    SmartMaintenanceJson = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable)
                {
                    GetSmartMaintenanceStatusMessage = Loc.T("Http_503");
                    SmartMaintenanceJson = httpEx.Message;
                }
                else
                {
                    GetSmartMaintenanceStatusMessage = Loc.T("Http_Other", (int?)httpEx.StatusCode);
                    SmartMaintenanceJson = Loc.T("St_ErrorDetail", httpEx.Message);
                }
            }
            catch (Exception ex)
            {
                GetSmartMaintenanceStatusColor = "#FF4444";
                GetSmartMaintenanceStatusMessage = Loc.T("St_Error");
                SmartMaintenanceJson = Loc.T("St_ErrorDetail", ex.Message);
            }
            finally
            {
                IsFetchingSmartMaintenance = false;
            }
        }



        [ObservableProperty]
        private string basicDataStatusMessage = string.Empty;

        [ObservableProperty]
        private string basicDataStatusColor = "#666666";

        [ObservableProperty]
        private ObservableCollection<VehicleProperty> basicVehicleDataList = new();

        [RelayCommand]
        private async Task LoadBasicVehicleDataAsync()
        {
            var token = await _oauthService!.GetValidTokenAsync(ClientId, _authEndpoint);
            if (token == null || string.IsNullOrEmpty(token.access_token))
            {
                BasicDataStatusColor = "#FF4444";
                BasicDataStatusMessage = Loc.T("Msg_NoToken");
                return;
            }

            try
            {
                BasicDataStatusColor = "#FFB81C"; // Yellow
                BasicDataStatusMessage = Loc.T("Basic_Fetching");
                string rawJson = await _restService!.GetBasicVehicleDataAsync(Vin, token.access_token, _restApiEndpoint);
                
                using var doc = JsonDocument.Parse(rawJson);
                BasicVehicleDataList.Clear();
                
                foreach (var property in doc.RootElement.EnumerateObject())
                {
                    string key = property.Name;
                    // Formatta la chiave come "bodyType" -> "BodyType"
                    if (key.Length > 0)
                    {
                        key = char.ToUpper(key[0]) + key.Substring(1);
                    }

                    string valueStr = property.Value.ToString();

                    BasicVehicleDataList.Add(new VehicleProperty 
                    { 
                        Key = key, 
                        Value = valueStr
                    });
                }
                BasicDataStatusColor = "#00AA00"; // Green
                BasicDataStatusMessage = Loc.T("Basic_Ok");
            }
            catch (HttpRequestException httpEx)
            {
                BasicDataStatusColor = "#FF4444";
                
                if (httpEx.StatusCode == System.Net.HttpStatusCode.BadRequest)
                {
                    BasicDataStatusMessage = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    BasicDataStatusMessage = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    BasicDataStatusMessage = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    BasicDataStatusMessage = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.InternalServerError)
                {
                    BasicDataStatusMessage = httpEx.Message;
                }
                else if (httpEx.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable)
                {
                    BasicDataStatusMessage = httpEx.Message;
                }
                else
                {
                    BasicDataStatusMessage = Loc.T("Http_Other", (int?)httpEx.StatusCode) + ": " + httpEx.Message;
                }
                BasicVehicleDataList.Clear();
            }
            catch (Exception ex)
            {
                BasicDataStatusColor = "#FF4444";
                BasicDataStatusMessage = Loc.T("St_ErrorDetail", ex.Message);
                BasicVehicleDataList.Clear();
            }
        }

        [RelayCommand]
        private async Task LoadInitialStateAndStreamAsync()
        {
            var token = await _oauthService!.GetValidTokenAsync(ClientId, _authEndpoint);
            if (token == null || string.IsNullOrEmpty(token.access_token))
            {
                LiveStreamJson = Loc.T("Msg_NoToken");
                return;
            }

            if (string.IsNullOrEmpty(Vin))
            {
                LiveStreamJson = Loc.T("Msg_NoVin");
                return;
            }

            try
            {
                LiveStreamStatusMessage = Loc.T("Live_Connecting");
                
                // 2. HANDOFF TO CONTINUOUS STREAMING (MQTT)
                var connectionResult = await StartMqttStreamingAsync(token);

                // Aggiorna la UI con il messaggio reale restituito dal server
                LiveStreamStatusMessage = connectionResult.Message;
                
                if (!connectionResult.IsSuccess)
                {
                    LiveStreamJson = Loc.T("Live_ConnectFailed");
                }
            }
            catch (Exception ex) when (ex.Message.Contains("403") || ex.Message.Contains("Forbidden"))
            {
                Log.Warning("Streaming negato (403): il veicolo è in sleep mode.");
                LiveStreamStatusMessage = Loc.T("Live_AccessDenied");
                LiveStreamJson = Loc.T("Live_SleepMode");
                MqttStatusText = Loc.T("Mqtt_RestError") + " (403)";
                MqttStatusColor = "#FF4444"; // Red
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Errore generico durante l'avvio dello streaming.");
                LiveStreamStatusMessage = Loc.T("Live_Unexpected");
                LiveStreamJson = Loc.T("Live_Details", ex.Message);
                MqttStatusText = Loc.T("Mqtt_RestError");
                MqttStatusColor = "#FF4444"; // Red
            }
        }

        private async Task<(bool IsSuccess, string Message)> StartMqttStreamingAsync(BmwTokenResponse token)
        {
            try
            {
                MqttStatusText = Loc.T("Mqtt_Connecting");
                MqttStatusColor = "#FFB81C";

                _mqttCts?.Cancel();
                _mqttCts = new CancellationTokenSource();

                var topic = !string.IsNullOrEmpty(_mqttTopic)
                    ? _mqttTopic
                    : $"customers/vehicles/{Vin}/stream";

                var clientId = $"BmwCarDataClient-{Guid.NewGuid().ToString().Substring(0, 8)}";

                // We try ID Token first as recommended for streaming password, and fallback to access_token if needed
                var password = string.IsNullOrEmpty(token.id_token) ? token.access_token : token.id_token;

                var options = new MQTTnet.Client.MqttClientOptionsBuilder()
                    .WithTcpServer(_mqttBroker, _mqttPort)
                    .WithCredentials(token.gcid ?? Gcid, password)
                    .WithProtocolVersion(MQTTnet.Formatter.MqttProtocolVersion.V500)
                    .WithClientId(clientId)
                    .WithCleanSession(true)
                    .WithKeepAlivePeriod(TimeSpan.FromSeconds(60))
                    .WithTimeout(TimeSpan.FromSeconds(10))
                    .WithTlsOptions(o => o.UseTls())
                    .Build();

                var result = await _mqttService!.ConnectToStreamWithResultAsync(options, topic, _mqttCts.Token);

                MqttStatusText = result.Message;
                MqttStatusColor = result.IsSuccess ? "#00AA00" : "#FF4444";
                
                return result;
            }
            catch (OperationCanceledException)
            {
                MqttStatusText = Loc.T("Mqtt_Disconnected");
                MqttStatusColor = "#FF4444";
                return (false, Loc.T("Live_Cancelled"));
            }
            catch (Exception ex)
            {
                MqttStatusText = Loc.T("St_ErrorDetail", ex.Message);
                MqttStatusColor = "#FF4444";
                return (false, $"🔴 Errore: {ex.Message}");
            }
        }

        [RelayCommand]
        private void CopyCode()
        {
            if (!string.IsNullOrEmpty(UserCode))
            {
                System.Windows.Clipboard.SetText(UserCode);
                PollingStatusMessage = Loc.T("Acc_CodeCopied");
            }
        }

        [RelayCommand]
        private async Task DeployContainersAsync()
        {
            var token = await _oauthService!.GetValidTokenAsync(ClientId, _authEndpoint);
            if (token == null || string.IsNullOrEmpty(token.access_token))
            {
                ContainerDeploymentStatus = Loc.T("Msg_NoToken");
                return;
            }

            string filePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "docs", "StreamingData.csv");
            if (!File.Exists(filePath))
            {
                // Try parent folders up to 4 levels up for development environments
                var currentDir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
                bool found = false;
                for (int i = 0; i < 4; i++)
                {
                    if (currentDir == null) break;
                    var testPath = Path.Combine(currentDir.FullName, "docs", "StreamingData.csv");
                    if (File.Exists(testPath))
                    {
                        filePath = testPath;
                        found = true;
                        break;
                    }
                    currentDir = currentDir.Parent;
                }

                if (!found)
                {
                    ContainerDeploymentStatus = Loc.T("Dep_CsvNotFound");
                    return;
                }
            }

            ContainerDeploymentStatus = Loc.T("Dep_ReadingCsv", System.IO.Path.GetFileName(filePath));

            try
            {
                var lines = await System.IO.File.ReadAllLinesAsync(filePath);
                if (lines.Length == 0)
                {
                    ContainerDeploymentStatus = Loc.T("Dep_CsvEmpty");
                    return;
                }

                // Parse columns
                var headerParts = lines[0].Split(';');
                int keyIndex = Array.FindIndex(headerParts, part => part.Trim().Equals("Technischer Bezeichner", StringComparison.OrdinalIgnoreCase));
                if (keyIndex == -1)
                {
                    ContainerDeploymentStatus = Loc.T("Dep_CsvNoColumn");
                    return;
                }

                // 1. Parse and Validate Keys
                var keys = new List<string>();
                for (int i = 1; i < lines.Length; i++)
                {
                    var line = lines[i];
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var parts = line.Split(';');
                    
                    if (parts.Length > keyIndex)
                    {
                        var cleanKey = parts[keyIndex].Trim().Trim('"');
                        
                        // CRITICAL FIX: Validate it's an actual BMW key (starts with "vehicle." and has no spaces)
                        if (cleanKey.StartsWith("vehicle.") && !cleanKey.Contains(" "))
                        {
                            keys.Add(cleanKey);
                        }
                    }
                }

                if (keys.Count == 0)
                {
                    ContainerDeploymentStatus = Loc.T("Dep_CsvNoKeys");
                    return;
                }

                // 2. Split the keys into the app's 3 containers (see ContainerPlan)
                var containers = ContainerPlan.All
                    .Select(g => new BmwContainer
                    {
                        Name = g.Name,
                        Purpose = g.Purpose,
                        TechnicalDescriptors = keys.Where(k => ContainerPlan.GroupFor(k) == g).Distinct().ToList()
                    })
                    .ToList();

                ContainerDeploymentStatus = Loc.T("Dep_Parsed", keys.Count, containers.Count, string.Join(", ", containers.Select(c => $"{c.Name} ({c.TechnicalDescriptors.Count})")));

                ContainerDeploymentStatus += "\n" + Loc.T("Dep_Provisioning");

                // 0. Read the ACTIVE containers first (1 call): never re-create existing
                //    ones and never exceed the BMW limit of 10 (CU-124).
                const int MaxContainers = 10;
                // name -> purpose of the ACTIVE containers
                var existingNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var listJson = await _restService!.GetContainersAsync(token.access_token, _restApiEndpoint);
                    using var listDoc = JsonDocument.Parse(listJson);
                    if (listDoc.RootElement.TryGetProperty("containers", out var list))
                    {
                        foreach (var c in list.EnumerateArray())
                        {
                            if (c.TryGetProperty("state", out var st) && st.GetString() == "ACTIVE" &&
                                c.TryGetProperty("name", out var nm) && nm.GetString() is string n)
                                existingNames[n] = c.TryGetProperty("purpose", out var pp) ? pp.GetString() ?? "" : "";
                        }
                    }
                    ContainerDeploymentStatus += "\n" + Loc.T("Dep_ActiveCount", existingNames.Count, MaxContainers);

                    // Containers this app no longer uses: they only take up room (nothing is deleted automatically)
                    var planned = new HashSet<string>(containers.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
                    foreach (var name in existingNames.Keys.Where(n => !planned.Contains(n)))
                        ContainerDeploymentStatus += "\n" + Loc.T("Dep_Unused", name);
                }
                catch (HttpRequestException ex)
                {
                    ContainerDeploymentStatus += "\n\n" + Loc.T("Dep_CannotRead", ex.Message);
                    return;
                }

                int activeCount = existingNames.Count;
                int successCount = 0;
                int failCount = 0;

                foreach (var container in containers)
                {
                    if (existingNames.TryGetValue(container.Name, out var existingPurpose))
                    {
                        if (string.Equals(existingPurpose, container.Purpose, StringComparison.OrdinalIgnoreCase))
                            ContainerDeploymentStatus += "\n\n" + Loc.T("Dep_Skip", container.Name);
                        else
                            ContainerDeploymentStatus += "\n\n" + Loc.T("Dep_Outdated", container.Name);
                        continue;
                    }
                    if (activeCount >= MaxContainers)
                    {
                        ContainerDeploymentStatus += "\n\n" + Loc.T("Dep_LimitReached", MaxContainers, container.Name);
                        break;
                    }

                    // 1. MUST CHECK FOR EMPTY DESCRIPTORS TO PREVENT CU-401 API ERROR
                    if (container.TechnicalDescriptors == null || container.TechnicalDescriptors.Count == 0)
                    {
                        ContainerDeploymentStatus += "\n\n" + Loc.T("Dep_SkipEmpty", container.Name);
                        continue; // Skip the API call completely
                    }

                    ContainerDeploymentStatus += "\n\n" + Loc.T("Dep_Deploying", container.Name, container.TechnicalDescriptors.Count);

                    var payload = new
                    {
                        name = container.Name,
                        purpose = container.Purpose,
                        technicalDescriptors = container.TechnicalDescriptors
                    };
                    var jsonPayload = System.Text.Json.JsonSerializer.Serialize(payload);

                    try
                    {
                        var resultJson = await _restService!.CreateContainerAsync(token.access_token, _restApiEndpoint, jsonPayload);
                        ContainerDeploymentStatus += "\n" + Loc.T("Dep_Success", container.Name, resultJson);
                        successCount++;
                        activeCount++;
                    }
                    catch (HttpRequestException httpEx)
                    {
                        ContainerDeploymentStatus += "\n" + Loc.T("Dep_Failed", $"{(int?)httpEx.StatusCode} {httpEx.StatusCode}", httpEx.Message);
                        failCount++;

                        // Errors that every following request would repeat: stop instead of wasting API calls
                        if (httpEx.Message.Contains("CU-429"))
                        {
                            ContainerDeploymentStatus += "\n\n" + Loc.T("Dep_RateLimit");
                            break;
                        }
                        if (httpEx.Message.Contains("CU-124"))
                        {
                            ContainerDeploymentStatus += "\n\n" + Loc.T("Dep_MaxContainers", MaxContainers);
                            break;
                        }
                    }
                    catch (Exception ex)
                    {
                        ContainerDeploymentStatus += "\n✗ " + Loc.T("St_ErrorDetail", ex.Message);
                        failCount++;
                    }
                }

                ContainerDeploymentStatus += $"\n\n==================================================";
                ContainerDeploymentStatus += "\n" + Loc.T("Dep_Finished", successCount, failCount);
                ContainerDeploymentStatus += $"\n==================================================";
            }
            catch (Exception ex)
            {
                ContainerDeploymentStatus = Loc.T("Dep_Aborted", ex.Message);
            }
        }

        [RelayCommand]
        private async Task DeleteAllContainersAsync()
        {
            var token = await _oauthService!.GetValidTokenAsync(ClientId, _authEndpoint);
            if (token == null || string.IsNullOrEmpty(token.access_token)) return;

            DeleteContainersStatus = Loc.T("Del_Fetching");
            try
            {
                // 1. Get current containers (fresh list: 1 call)
                var json = await _restService!.GetContainersAsync(token.access_token, _restApiEndpoint);
                ContainersJson = json;
                UpdateContainerRows(json);

                // The API deletes by containerId (13 chars), not by name
                var targets = ContainerRows.Where(r => r.IsActive && !string.IsNullOrEmpty(r.Id)).ToList();
                if (targets.Count == 0)
                {
                    DeleteContainersStatus = Loc.T("Del_None");
                    return;
                }

                var t = Localization.TranslationSource.Instance;
                if (!Confirm(t["Containers_DeleteConfirmTitle"], string.Format(t["Containers_DeleteAllConfirm"], targets.Count)))
                {
                    DeleteContainersStatus = "";
                    return;
                }

                DeleteContainersStatus = Loc.T("Del_Found", targets.Count) + "\n";

                // 2. Delete them, one by one
                foreach (var row in targets)
                {
                    try
                    {
                        await _restService.DeleteContainerAsync(row.Id, token.access_token, _restApiEndpoint);
                        DeleteContainersStatus += "\n" + Loc.T("Del_Deleted", row.Name, row.Id);
                        ContainerRows.Remove(row);
                        var slot = SlotFor(row.Name);
                        if (slot != null && slot.ContainerId == row.Id) slot.ContainerId = "—";
                    }
                    catch (HttpRequestException ex)
                    {
                        DeleteContainersStatus += $"\n✗ {row.Name} ({row.Id}): {ex.Message}";
                        if (ex.Message.Contains("CU-429"))
                        {
                            DeleteContainersStatus += "\n\n" + Loc.T("Dep_RateLimit");
                            break;
                        }
                    }
                }
                OnPropertyChanged(nameof(ContainerCountText));
                DeleteContainersStatus += "\n\n" + Loc.T("Del_Done");
            }
            catch (Exception ex)
            {
                DeleteContainersStatus = Loc.T("Del_Error", ex.Message);
            }
        }

        // Dashboard packages: one per container of ContainerPlan (Essentials, Electric, Details)
        public TelematicsContainerItem Essentials { get; } = new() { Name = "Essentials", Group = ContainerPlan.Essentials, ContainerId = "—" };
        public TelematicsContainerItem Electric { get; } = new() { Name = "Electric", Group = ContainerPlan.Electric, ContainerId = "—" };
        public TelematicsContainerItem Details { get; } = new() { Name = "Details", Group = ContainerPlan.Details, ContainerId = "—" };
        public IReadOnlyList<TelematicsContainerItem> Packages => new[] { Essentials, Electric, Details };

        public async Task LoadAllContainerIdsAsync()
        {
            var token = await _oauthService!.GetValidTokenAsync(ClientId, _authEndpoint);
            if (token == null || string.IsNullOrEmpty(token.access_token)) return;

            try
            {
                // Una sola chiamata per prendere tutta la lista
                string containersJson = await _restService!.GetContainersAsync(token.access_token, _restApiEndpoint);
                UpdateContainerRows(containersJson);   // page-3 list, no extra call
                
                using var doc = JsonDocument.Parse(containersJson);
                if (doc.RootElement.TryGetProperty("containers", out var containersArray))
                {
                    foreach (var container in containersArray.EnumerateArray())
                    {
                        string name = container.GetProperty("name").GetString() ?? string.Empty;
                        string id = container.GetProperty("containerId").GetString() ?? string.Empty;
                        string state = container.GetProperty("state").GetString() ?? string.Empty;

                        if (state == "ACTIVE")
                        {
                            // Assegna istantaneamente l'ID al pacchetto corretto nella UI
                            MapIdToContainerItem(name, id);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Errore durante il pre-caricamento dei Container ID.");
            }
        }

        private void MapIdToContainerItem(string bmwName, string id)
        {
            var slot = SlotFor(bmwName);
            if (slot != null) slot.ContainerId = id;
        }

        /// <summary>The Dashboard package that uses a container with this name, or null (foreign or old containers).</summary>
        private TelematicsContainerItem? SlotFor(string bmwName)
        {
            var group = ContainerPlan.ByName(bmwName);
            return group == null ? null : Packages.FirstOrDefault(p => p.Group == group);
        }

        // ---- Readable container list (page 3) with a Delete button per container ----

        /// <summary>Containers on the BMW account, as last read (no extra API call).</summary>
        public ObservableCollection<ContainerRow> ContainerRows { get; } = new();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ContainersShowList))]
        private bool containersShowRawJson;

        public bool ContainersShowList => !ContainersShowRawJson;
        public string ContainerCountText => string.Format(Localization.TranslationSource.Instance["Containers_Count"], ContainerRows.Count(r => r.IsActive));
        public bool HasDeleteStatus => !string.IsNullOrWhiteSpace(DeleteContainersStatus);

        partial void OnDeleteContainersStatusChanged(string value) => OnPropertyChanged(nameof(HasDeleteStatus));

        /// <summary>Rebuilds the readable list from a /customers/containers response.</summary>
        private void UpdateContainerRows(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("containers", out var list)) return;

                ContainerRows.Clear();
                foreach (var c in list.EnumerateArray())
                {
                    string Get(string p) => c.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                    var name = Get("name");
                    var slot = SlotFor(name);
                    ContainerRows.Add(new ContainerRow
                    {
                        Id = Get("containerId"),
                        Name = name,
                        Purpose = Get("purpose"),
                        State = Get("state"),
                        Created = DateTime.TryParse(Get("created"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt) ? dt.ToLocalTime().ToString("d") : "",
                        SlotName = slot?.Name,
                    });
                }
                OnPropertyChanged(nameof(ContainerCountText));
            }
            catch (JsonException) { /* not a container list (error text): keep the previous rows */ }
        }

        /// <summary>Plain-language confirmation for an irreversible action. Returns true on "Yes".</summary>
        private static bool Confirm(string title, string text) =>
            MessageBox.Show(text.Replace("\\n", "\n"), title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

        [RelayCommand]
        private async Task DeleteContainerAsync(ContainerRow? row)
        {
            if (row == null || row.IsBusy) return;
            var t = Localization.TranslationSource.Instance;

            var text = string.Format(t["Containers_DeleteConfirm"], row.Name, row.Id);
            if (row.SlotName != null) text += "\\n\\n" + string.Format(t["Containers_DeleteUsedWarning"], row.SlotName);
            if (!Confirm(t["Containers_DeleteConfirmTitle"], text)) return;

            var token = await _oauthService!.GetValidTokenAsync(ClientId, _authEndpoint);
            if (token == null || string.IsNullOrEmpty(token.access_token))
            {
                DeleteContainersStatus = "⚠️ " + Loc.T("Msg_NoToken");
                return;
            }

            row.IsBusy = true;
            try
            {
                await _restService!.DeleteContainerAsync(row.Id, token.access_token, _restApiEndpoint);
                DeleteContainersStatus = Loc.T("Del_Deleted", row.Name, row.Id);
                ContainerRows.Remove(row);
                OnPropertyChanged(nameof(ContainerCountText));

                // The Dashboard package no longer has a container
                var slot = SlotFor(row.Name);
                if (slot != null && slot.ContainerId == row.Id) slot.ContainerId = "—";
            }
            catch (HttpRequestException ex)
            {
                DeleteContainersStatus = $"✗ {row.Name} ({row.Id}): {ex.Message}";
            }
            finally
            {
                row.IsBusy = false;
            }
        }

        private async Task ToggleContainerExecutionAsync(TelematicsContainerItem item)
        {
            if (!item.IsActive)
            {
                item.Data = Loc.T("Pkg_Closed");
                return;
            }

            // Errors stay visible in the open package panel (no auto-close)
            if (string.IsNullOrEmpty(item.ContainerId) || item.ContainerId == "—" || item.ContainerId == "NON TROVATO" || item.ContainerId.EndsWith(" Domain"))
            {
                item.Data = Loc.T("Pkg_NoContainer");
                return;
            }

            if (item.IsBusy) return;
            item.IsBusy = true;
            try
            {
                var token = await _oauthService!.GetValidTokenAsync(ClientId, _authEndpoint);
                if (token == null || string.IsNullOrEmpty(token.access_token))
                {
                    item.Data = "⚠️ " + Loc.T("Msg_NoToken");
                    return;
                }

                item.Data = Loc.T("Pkg_Downloading");
                // Usa direttamente l'ID già presente nell'header!
                item.Data = await _restService!.GetTelematicDataForContainerAsync(Vin, item.ContainerId, token.access_token, _restApiEndpoint);
            }
            catch (Exception ex)
            {
                item.Data = "❌ " + Loc.T("St_ErrorDetail", ex.Message);
            }
            finally
            {
                item.IsBusy = false;
            }
        }
    }



    /// <summary>One container of the BMW account, as shown in the page-3 list.</summary>
    public partial class ContainerRow : ObservableObject
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Purpose { get; init; } = "";
        public string State { get; init; } = "";
        public string Created { get; init; } = "";
        /// <summary>Dashboard package using this container (e.g. "Cabin"), or null if unused.</summary>
        public string? SlotName { get; init; }

        public bool IsActive => State == "ACTIVE";
        public bool IsUsed => SlotName != null;
        public bool IsUnused => SlotName == null;
        public string UsageText => IsUsed
            ? string.Format(Localization.TranslationSource.Instance["Containers_UsedBy"], SlotName)
            : Localization.TranslationSource.Instance["Containers_Unused"];
        public string DetailsText => $"ID: {Id}   ·   {State}   ·   {Created}";

        [ObservableProperty]
        private bool isBusy;
    }

    public class VehicleProperty
    {
        public string Key { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
    }

    public partial class TelematicsContainerItem : ObservableObject
    {
        /// <summary>The container this package reads (see ContainerPlan).</summary>
        public ContainerGroup? Group { get; init; }
        public string Title => Localization.TranslationSource.Instance[$"Package_{Name}_Title"];
        public string Description => Localization.TranslationSource.Instance[$"Package_{Name}_Desc"];

        public TelematicsContainerItem()
        {
            // Packages live as long as the app: re-translate title/description on language switch
            Localization.TranslationSource.Instance.PropertyChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(Title));
                OnPropertyChanged(nameof(Description));
                OnPropertyChanged(nameof(FetchText));
            };
        }

        [ObservableProperty] private string name = string.Empty;
        [ObservableProperty] private string containerId = string.Empty;
        [ObservableProperty] private string data = string.Empty;
        [ObservableProperty] private bool isActive;
        
        public Action<TelematicsContainerItem, bool>? OnActiveChanged { get; set; }

        partial void OnIsActiveChanged(bool value)
        {
            OnActiveChanged?.Invoke(this, value);
        }

        // ---- Readable presentation of Data (see TelematicsFormatter) ----

        /// <summary>Parsed telematic data; null while Data holds a status/error text.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsStructured), nameof(ShowStructured), nameof(ShowPlainText), nameof(VisibleGroups), nameof(SummaryText), nameof(NoValuesVisible), nameof(FetchText), nameof(FetchIcon))]
        private TelematicsSnapshot? snapshot;

        // ---- One-shot REST request (not streaming): "Download" / "Refresh" button ----

        /// <summary>A request for this package is running.</summary>
        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(FetchCommand))]
        private bool isBusy;

        /// <summary>Downloads (or downloads again) the package data: 1 CarData API call.</summary>
        [RelayCommand(CanExecute = nameof(CanFetch))]
        private void Fetch()
        {
            if (IsActive) OnActiveChanged?.Invoke(this, true);   // already open: refresh
            else IsActive = true;                                  // opens and downloads
        }

        private bool CanFetch() => !IsBusy;

        /// <summary>Hides the package data (no API call).</summary>
        [RelayCommand]
        private void Close() => IsActive = false;

        public string FetchText => Localization.TranslationSource.Instance[Snapshot != null ? "Telemetry_Refresh" : "Telemetry_Fetch"];
        public ModernWpf.Controls.Symbol FetchIcon => Snapshot != null ? ModernWpf.Controls.Symbol.Refresh : ModernWpf.Controls.Symbol.Download;

        /// <summary>Also list the keys for which the vehicle sent no value.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(VisibleGroups), nameof(NoValuesVisible))]
        private bool showEmpty;

        /// <summary>Show the original JSON instead of the readable view.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ShowStructured), nameof(ShowPlainText), nameof(NoValuesVisible))]
        private bool showRawJson;

        partial void OnDataChanged(string value) => Snapshot = TelematicsFormatter.TryParse(value);

        public bool IsStructured => Snapshot != null;
        public bool ShowStructured => IsStructured && !ShowRawJson;
        public bool ShowPlainText => !IsStructured || ShowRawJson;
        public bool NoValuesVisible => ShowStructured && Snapshot!.FilledCount == 0 && !ShowEmpty;

        public string SummaryText => Snapshot == null ? string.Empty
            : string.Format(Localization.TranslationSource.Instance["Telemetry_Summary"], Snapshot.FilledCount, Snapshot.EmptyCount);

        public List<TelematicsGroup> VisibleGroups => Snapshot == null ? new()
            : Snapshot.Groups
                .Select(g => new TelematicsGroup { Title = g.Title, Icon = g.Icon, Entries = g.Entries.Where(e => ShowEmpty || e.HasValue).ToList() })
                .Where(g => g.Entries.Count > 0)
                .ToList();
    }
}
