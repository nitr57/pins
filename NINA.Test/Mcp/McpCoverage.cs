// SPDX-License-Identifier: MPL-2.0

namespace NINA.Test.Mcp {

    /// <summary>
    /// What of pins an AI client can use over MCP: a tool, a resource, or deliberately nothing and why. Checked by
    /// <see cref="McpCoverageTest"/>. "Not yet" marks what could become a tool later.
    /// </summary>
    internal static class McpCoverage {

        internal enum Kind {
            Tool,
            Resource,
            No
        }

        internal sealed record Entry(Kind Kind, string Text);

        private const string Internal = "Internal wiring between pins' own parts, nothing a user does";

        private const string Raw = "Raw driver commands: no check could tell what they do to the hardware";

        private const string Ui = "Only changes what is shown on a screen";

        private const string InTemplate = "Not yet on its own; a target template or saved sequence that contains it can be used";

        public static IReadOnlyDictionary<string, Entry> Table { get; } = Build();

        private static Dictionary<string, Entry> Build() {
            var table = new Dictionary<string, Entry>();

            void Tool(string tool, params string[] functions) => Add(Kind.Tool, tool, functions);
            void Resource(string uri, params string[] functions) => Add(Kind.Resource, uri, functions);
            void No(string reason, params string[] functions) => Add(Kind.No, reason, functions);

            void Add(Kind kind, string text, string[] functions) {
                foreach (var function in functions) {
                    table.Add(function, new Entry(kind, text));
                }
            }

            // ----- Every device -----
            Tool("connect_device", "IDeviceMediator.Connect");
            Tool("disconnect_device", "IDeviceMediator.Disconnect");
            Resource("pins://status", "IDeviceMediator.GetInfo");
            No("Choosing a device belongs to the setup in Touch-N-Stars; INDI drivers have select_indi_driver", "IDeviceMediator.Rescan");
            No(Raw, "IDeviceMediator.Action", "IDeviceMediator.SendCommandString", "IDeviceMediator.SendCommandBool", "IDeviceMediator.SendCommandBlind");
            No(Internal, "IDeviceMediator.RegisterConsumer", "IDeviceMediator.RemoveConsumer", "IDeviceMediator.Broadcast", "IDeviceMediator.GetDevice");

            // ----- Camera -----
            Tool("capture_image", "ICameraMediator.Capture", "ICameraMediator.Download", "ICameraMediator.SetBinning");
            Tool("stop_all", "ICameraMediator.AbortExposure");
            Tool("cool_camera", "ICameraMediator.CoolCamera");
            Tool("warm_camera", "ICameraMediator.WarmCamera");
            No("A video stream has no use for a language model; capture_image and get_image_preview show single frames", "ICameraMediator.LiveView");
            No("Not yet: set once in the profile", "ICameraMediator.SetReadoutMode", "ICameraMediator.SetReadoutModeForNormalImages", "ICameraMediator.SetUSBLimit", "ICameraMediator.SetDewHeater");
            No(Ui, "ICameraMediator.SetSubSambleRectangle");
            No(Internal, "ICameraMediator.RegisterCaptureBlock", "ICameraMediator.ReleaseCaptureBlock", "ICameraMediator.IsFreeToCapture", "IGuideCameraMediator.TryRegisterCaptureBlock");

            // ----- Mount -----
            Tool("slew_mount", "ITelescopeMediator.SlewToCoordinatesAsync", "ITelescopeMediator.WaitForSlew");
            Tool("set_tracking", "ITelescopeMediator.SetTrackingEnabled");
            Tool("park_mount", "ITelescopeMediator.ParkTelescope");
            Tool("unpark_mount", "ITelescopeMediator.UnparkTelescope");
            Tool("home_mount", "ITelescopeMediator.FindHome");
            Tool("stop_all", "ITelescopeMediator.StopSlew");
            Tool("plate_solve", "ITelescopeMediator.Sync");
            Resource("pins://status", "ITelescopeMediator.GetCurrentPosition");
            No("Moves without a target and needs somebody watching: for the hand controller in Touch-N-Stars", "ITelescopeMediator.MoveAxis", "ITelescopeMediator.PulseGuide");
            No("Alt/Az targets are fixed to the ground and easy to get wrong; slew_mount takes sky coordinates", "ITelescopeMediator.SlewToTopocentricCoordinates");
            No("Not yet outside a sequence: add_target puts NINA's flip trigger into every target", "ITelescopeMediator.MeridianFlip");
            No("Not yet: only sidereal tracking is offered", "ITelescopeMediator.SetTrackingMode", "ITelescopeMediator.SetCustomTrackingRate");
            No("Camera release over the mount's snap port, a rare wiring of DSLRs", "ITelescopeMediator.SendToSnapPort");
            No(Internal, "ITelescopeMediator.DestinationSideOfPier", "ITelescopeMediator.RaiseBeforeMeridianFlip", "ITelescopeMediator.RaiseAfterMeridianFlip");

            // ----- Focuser, filter wheel, rotator -----
            Tool("move_focuser", "IFocuserMediator.MoveFocuser");
            Tool("run_autofocus", "IFocuserMediator.BroadcastAutoFocusRunStarting", "IFocuserMediator.BroadcastSuccessfulAutoFocusRun", "IFocuserMediator.BroadcastNewAutoFocusPoint");
            No("move_focuser takes the absolute position, which get_status shows", "IFocuserMediator.MoveFocuserRelative", "IFocuserMediator.MoveFocuserByTemperatureRelative");
            No("Not yet: set once in the device's settings", "IFocuserMediator.ToggleTempComp", "IFocuserMediator.SetMaxStep", "IFocuserMediator.SetReverse", "IRotatorMediator.SetReverse");
            No(Internal, "IFocuserMediator.BroadcastUserFocused", "IRotatorMediator.GetTargetPosition", "IRotatorMediator.GetTargetMechanicalPosition");
            Tool("change_filter", "IFilterWheelMediator.ChangeFilter");
            Tool("move_rotator", "IRotatorMediator.Move", "IRotatorMediator.MoveMechanical", "IRotatorMediator.MoveRelative");
            No("A sky angle comes from a plate solve, never from a guess", "IRotatorMediator.Sync");

            // ----- Flat device, dome, switches -----
            Tool("control_flat_device", "IFlatDeviceMediator.SetBrightness", "IFlatDeviceMediator.CloseCover", "IFlatDeviceMediator.OpenCover", "IFlatDeviceMediator.ToggleLight");
            Tool("control_dome", "IDomeMediator.OpenShutter", "IDomeMediator.CloseShutter", "IDomeMediator.EnableFollowing", "IDomeMediator.DisableFollowing",
                "IDomeMediator.Park", "IDomeMediator.FindHome", "IDomeMediator.SlewToAzimuth");
            No("Following the mount does this", "IDomeMediator.SyncToScopeCoordinates", "IDomeMediator.WaitForDomeSynchronization");
            Tool("set_switch", "ISwitchMediator.SetSwitchValue", "ISwitchMediator.SetSwitchValueByIdentity");

            // ----- Guider -----
            Tool("start_guiding", "IGuiderMediator.StartGuiding", "IGuiderMediator.AutoSelectGuideStar", "IGuiderMediator.ClearCalibration");
            Tool("stop_guiding", "IGuiderMediator.StopGuiding");
            Tool("get_guider_report", "IGuiderMediator.StartRMSRecording", "IGuiderMediator.GetRMSRecording", "IGuiderMediator.StopRMSRecording",
                "IAdvancedGuider.GetStatus", "IAdvancedGuider.GetRecentSteps", "IAdvancedGuider.GetRecentAlerts", "IAdvancedGuider.GetCalibration", "IAdvancedGuider.GetSettings");
            No("Not yet outside a sequence, which dithers by itself", "IGuiderMediator.Dither", "IAdvancedGuider.DitherBy");
            No("Only for comets and set by the sequence", "IGuiderMediator.SetShiftRate", "IGuiderMediator.StopShifting");
            No(Internal, "IGuiderMediator.GetLockPosition");
            No("Not yet: tuning the guider stays with the user and the Guiding Coach", "IAdvancedGuider.TrySetSetting", "IAdvancedGuider.StartLooping",
                "IAdvancedGuider.StopLooping", "IAdvancedGuider.SetPaused", "IAdvancedGuider.SelectGuideStar");
            No("The live picture of the guider belongs on a screen", "IAdvancedGuider.GetLatestFrame");
            No("Needs the telescope covered by hand", "IAdvancedGuider.BuildDarkLibrary");
            Tool("get_guiding_coach_report", "IGuidingCoach.GetCoachStatus", "IGuidingCoach.GetCoachHistory");
            No("Not yet: a coach run takes minutes under the sky and is led by the user", "IGuidingCoach.StartCoach", "IGuidingCoach.SkipCoachStep",
                "IGuidingCoach.CancelCoach", "IGuidingCoach.ApplyCoachActions", "IGuidingCoach.DismissHint");
            Tool("list_guide_incidents", "IGuideIncidentRecorder.GetIncidents");
            Tool("get_guide_incident", "IGuideIncidentRecorder.GetIncident");
            No("Pictures and archives of an incident stay in pins; the tool describes them", "IGuideIncidentRecorder.GetIncidentImage",
                "IGuideIncidentRecorder.GetIncidentCrops", "IGuideIncidentRecorder.WriteIncidentArchive");
            No("Keeping and deleting recordings is the user's decision", "IGuideIncidentRecorder.SetIncidentKept", "IGuideIncidentRecorder.DeleteIncident",
                "IGuideIncidentRecorder.DeleteAllIncidents", "IGuideIncidentRecorder.MarkIncident");

            // ----- INDI -----
            Tool("list_indi_drivers", "IIndiAccess.GetDriversAsync");
            Tool("get_indi_setup", "IIndiAccess.CheckSetupAsync");
            Tool("get_indi_messages", "IIndiAccess.GetMessages");
            Tool("select_indi_driver", "IIndiAccess.IsStartable", "IIndiAccess.EnsureServerAsync", "IIndiAccess.GetDevicesOf");

            // ----- Images -----
            Tool("capture_image", "IImagingMediator.CaptureImage", "IImagingMediator.CaptureAndPrepareImage", "IImagingMediator.PrepareImage", "IImageSaveMediator.Enqueue");
            No(Ui, "IImagingMediator.StartLiveView", "IImagingMediator.DestroyImage", "IImagingMediator.SetImage", "IImagingMediator.GetImageRotation",
                "IImagingMediator.SetImageRotation", "IImagingMediator.SetSubSambleRectangle", "IApplicationMediator.ChangeTab", "IApplicationMediator.LoadImagingLayout");
            No(Internal, "IImageSaveMediator.Shutdown", "IApplicationStatusMediator.StatusUpdate");

            // ----- Advanced sequence -----
            Resource("pins://sequence", "ISequenceMediator.GetAllTargetsInAdvancedSequence", "ISequenceMediator.GetAdvancedSequencerCurrentRunningItems");
            Resource("pins://status", "ISequenceMediator.IsAdvancedSequenceRunning");
            Tool("list_target_templates", "ISequenceMediator.GetDeepSkyObjectContainerTemplates");
            Tool("load_sequence", "ISequenceMediator.SetAdvancedSequence");
            Tool("add_target", "ISequenceMediator.AddAdvancedTarget");
            Tool("start_sequence", "ISequenceMediator.StartAdvancedSequence");
            Tool("stop_sequence", "ISequenceMediator.CancelAdvancedSequence");
            Tool("save_sequence", "ISequenceMediator.SaveContainer", "ISequenceMediator.GetAdvancedSequencerSavePath");
            No("The simple sequencer is not used on pins", "ISequenceMediator.AddSimpleTarget", "ISequenceMediator.GetAllTargetsInSimpleSequence");
            No(Ui, "ISequenceMediator.SwitchToAdvancedView", "ISequenceMediator.SwitchToOverview", "ISequenceMediator.AddTargetToTargetList");
            No(Internal, "ISequenceMediator.RegisterSequenceNavigation");

            // ----- Instructions: the tool that does the same outside a sequence -----
            Tool("run_autofocus", "Sequence.RunAutofocus");
            Tool("cool_camera", "Sequence.CoolCamera");
            Tool("warm_camera", "Sequence.WarmCamera");
            Tool("connect_device", "Sequence.ConnectEquipment", "Sequence.ConnectAllEquipment");
            Tool("disconnect_device", "Sequence.DisconnectEquipment", "Sequence.DisconnectAllEquipment");
            Tool("control_dome", "Sequence.CloseDomeShutter", "Sequence.DisableDomeSynchronization", "Sequence.EnableDomeSynchronization",
                "Sequence.FindHomeDome", "Sequence.OpenDomeShutter", "Sequence.ParkDome", "Sequence.SlewDomeAzimuth");
            Tool("change_filter", "Sequence.SwitchFilter");
            Tool("control_flat_device", "Sequence.CloseCover", "Sequence.OpenCover", "Sequence.SetBrightness", "Sequence.ToggleLight");
            Tool("move_focuser", "Sequence.MoveFocuserAbsolute");
            Tool("start_guiding", "Sequence.StartGuiding");
            Tool("stop_guiding", "Sequence.StopGuiding");
            Tool("capture_image", "Sequence.TakeExposure");
            Tool("center_target", "Sequence.Center");
            Tool("plate_solve", "Sequence.SolveAndSync");
            Tool("move_rotator", "Sequence.MoveRotatorMechanical");
            Tool("set_switch", "Sequence.SetSwitchValue");
            Tool("home_mount", "Sequence.FindHome");
            Tool("park_mount", "Sequence.ParkScope");
            Tool("unpark_mount", "Sequence.UnparkScope");
            Tool("set_tracking", "Sequence.SetTracking");
            Tool("slew_mount", "Sequence.SlewScopeToRaDec");
            Tool("save_sequence", "Sequence.SaveSequence");
            Tool("add_target", "Sequence.SmartExposure", "Sequence.DeepSkyObjectContainer", "Sequence.MeridianFlipTrigger", "Sequence.DitherAfterExposures");

            No("Runs any program on the box", "Sequence.ExternalScript");
            No("Changes every setting at once; the user picks the profile", "Sequence.SwitchProfile");
            No(InTemplate,
                "Sequence.DewHeater", "Sequence.SetReadoutMode", "Sequence.SetUSBLimit", "Sequence.SynchronizeDome", "Sequence.Dither",
                "Sequence.AutoBrightnessFlat", "Sequence.AutoExposureFlat", "Sequence.SkyFlat", "Sequence.TrainedDarkFlatExposure", "Sequence.TrainedFlatExposure",
                "Sequence.MoveFocuserByTemperature", "Sequence.MoveFocuserRelative", "Sequence.TakeManyExposures", "Sequence.TakeSubframeExposure",
                "Sequence.CenterAndRotate", "Sequence.SolveAndRotate", "Sequence.SlewScopeToAltAz", "Sequence.SlewToGuiderCalibrationPosition",
                "Sequence.GlobalConstant", "Sequence.GlobalVariable", "Sequence.ResetVariable", "Sequence.ResetVariableToDate", "Sequence.Variable",
                "Sequence.Annotation", "Sequence.LoadImagingLayout", "Sequence.MessageBox",
                "Sequence.WaitUntilSafe", "Sequence.WaitForAltitude", "Sequence.WaitForMoonAltitude", "Sequence.WaitForSunAltitude", "Sequence.WaitForTime",
                "Sequence.WaitForTimeSpan", "Sequence.WaitUntil", "Sequence.WaitUntilAboveHorizon",
                "Sequence.AutofocusAfterExposures", "Sequence.AutofocusAfterFilterChange", "Sequence.AutofocusAfterHFRIncreaseTrigger",
                "Sequence.AutofocusAfterTemperatureChangeTrigger", "Sequence.AutofocusAfterTimeTrigger", "Sequence.ReconnectOnDownloadFailure",
                "Sequence.ReconnectTrigger", "Sequence.SynchronizeDomeTrigger", "Sequence.RestoreGuiding", "Sequence.ProgrammableMeridianFlipTrigger",
                "Sequence.CenterAfterDriftTrigger", "Sequence.TriggerOnUnsafe", "Sequence.CustomTrigger",
                "Sequence.AboveHorizonCondition", "Sequence.AltitudeCondition", "Sequence.LoopCondition", "Sequence.LoopWhile", "Sequence.LoopWhileUnsafe", "Sequence.MoonAltitudeCondition",
                "Sequence.MoonIlluminationCondition", "Sequence.SafetyMonitorCondition", "Sequence.SunAltitudeCondition", "Sequence.TimeCondition", "Sequence.TimeSpanCondition",
                "Sequence.ConditionalContainer", "Sequence.LinkedTemplateContainer", "Sequence.ParallelContainer", "Sequence.SequentialContainer");
            No("The fixed frame of every sequence", "Sequence.EndAreaContainer", "Sequence.SequenceRootContainer", "Sequence.StartAreaContainer", "Sequence.TargetAreaContainer");

            return table;
        }
    }
}
