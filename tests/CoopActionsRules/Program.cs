using System;
using System.Linq;
using System.Numerics;
using SilkConnect.CoopActions;

int passed = 0;

void Check(bool condition, string message)
{
    if (!condition) throw new Exception("CoopActionsRules check failed: " + message);
    passed++;
}

// 1. Metadata & attribution invariants.
Check(!string.IsNullOrWhiteSpace(CoopActionsMetadata.InGameAttributionBanner), "Attribution banner is non-empty");
Check(CoopActionsMetadata.InGameAttributionBanner.Contains("JadeWithinInk/SSMP", StringComparison.Ordinal),
    "Attribution banner explicitly names JadeWithinInk/SSMP");
Check(CoopActionsMetadata.UpstreamSourceRepo.Contains("JadeWithinInk/SSMP", StringComparison.Ordinal),
    "Upstream repo URL is recorded");
Check(CoopActionsMetadata.ProtocolVersion == 4, "ProtocolVersion bumped to 4 for Phase 3 combo wire messages");

// 2. Host rule flags & master gating.
var allRules = CoopActionHostRules.Default;
Check(allRules.MasterEnabled && allRules.CoopBounce && allRules.CoopTether && allRules.CoopAid &&
      allRules.CoopCarry && allRules.CoopCocoonCrawl && allRules.CoopClash && allRules.CoopGuard &&
      allRules.CoopCrossSilk && allRules.CoopDuet && allRules.CoopSilkCombos,
    "Default rules enable all 9 actions + silk combos");

var masterOff = allRules.WithFlag(CoopActionRuleFlags.MasterEnabled, false);
Check(!masterOff.MasterEnabled && !masterOff.CoopBounce && !masterOff.CoopSilkCombos,
    "Disabling master disables effective child flags");
Check(masterOff.HasRaw(CoopActionRuleFlags.CoopBounce) && masterOff.HasRaw(CoopActionRuleFlags.CoopSilkCombos),
    "Disabling master preserves raw child choices");

var singleOff = allRules.WithFlag(CoopActionRuleFlags.CoopCarry, false);
Check(!singleOff.CoopCarry && singleOff.CoopBounce && singleOff.CoopSilkCombos,
    "Disabling individual rule affects only that rule");

// 3. Keybind presets.
Check(CoopKeyPresets.Normalize(0) == CoopKeyPreset.G, "Default preset 0 is G");
Check(CoopKeyPresets.Normalize(-1) == CoopKeyPreset.G, "Negative preset falls back to G");
Check(CoopKeyPresets.Normalize(99) == CoopKeyPreset.G, "Overflow preset falls back to G");
Check(CoopKeyPresets.Normalize((int)CoopKeyPreset.None) == CoopKeyPreset.None, "None preset preserved");
Check(CoopKeyPresets.Labels.Length == (int)CoopKeyPreset.None + 1, "Labels cover every CoopKeyPreset");

// 4. Phase 0 + Phase 1 wire codec round-trips & malformed payload rejection.
var helloBytes = CoopWireCodec.EncodeClientHello(CoopActionsMetadata.ProtocolVersion);
Check(CoopWireCodec.TryDecodeClientHello(helloBytes, out ushort decodedProto) &&
      decodedProto == CoopActionsMetadata.ProtocolVersion, "ClientHello round-trips");
Check(!CoopWireCodec.TryDecodeClientHello(Array.Empty<byte>(), out _), "Empty hello rejected");
Check(!CoopWireCodec.TryDecodeClientHello(new byte[] { 1, 0, 0 }, out _), "Zero protocol hello rejected");

var snapMsg = new CoopHostSnapshotMessage(CoopActionsMetadata.ProtocolVersion, singleOff, new ushort[] { 0, 1 });
var snapBytes = CoopWireCodec.EncodeHostSnapshot(snapMsg);
Check(CoopWireCodec.TryDecodeHostSnapshot(snapBytes, out var decodedSnap) &&
      decodedSnap.HostProtocolVersion == CoopActionsMetadata.ProtocolVersion &&
      decodedSnap.Rules == singleOff &&
      decodedSnap.ReadyPeerIds.SequenceEqual(new ushort[] { 0, 1 }),
    "HostSnapshot round-trips with 0-indexed host");
Check(!CoopWireCodec.TryDecodeHostSnapshot(new byte[] { 2, 2, 0, 0, 0, 5 }, out _), "Truncated peer list rejected");

var pulseIn = new CoopPeerPulseMessage(
    0,
    CoopPeerStateFlags.NeedolinPerforming | CoopPeerStateFlags.CarryReady | CoopPeerStateFlags.CanBeAided | CoopPeerStateFlags.CanSharpDart,
    BraceStance.Air,
    12345u,
    67890u,
    new TetherSignal(TetherMode.Anchor, 1, 111u, 222u),
    new CarrySignal(CarryMode.Riding, 0, 333u, 444u, true),
    new CrossSilkSignal(CrossSilkMode.Live, 1, 555u, 777u));
var pulseBytes = CoopWireCodec.EncodePeerPulse(pulseIn);
Check(CoopWireCodec.TryDecodePeerPulse(pulseBytes, out var pulseOut) &&
      pulseOut.SenderId == 0 && pulseOut.Flags == pulseIn.Flags &&
      pulseOut.Brace == BraceStance.Air && pulseOut.BraceToken == 12345u && pulseOut.AidToken == 67890u &&
      pulseOut.Tether == pulseIn.Tether && pulseOut.Carry == pulseIn.Carry &&
      pulseOut.CrossSilk == pulseIn.CrossSilk,
    "PeerActionPulse v3 round-trips including CrossSilkSignal");
Check(!CoopWireCodec.TryDecodePeerPulse(new byte[] { 10, 0, 0 }, out _), "Truncated pulse rejected");

var bounceBytes = CoopWireCodec.EncodeBounceImpact(new CoopBounceImpactMessage(1, 0, 99u, 12.5f, -4.25f));
Check(CoopWireCodec.TryDecodeBounceImpact(bounceBytes, out var bounceOut) &&
      bounceOut.JumperId == 1 && bounceOut.SupportId == 0 && bounceOut.BraceToken == 99u && bounceOut.X == 12.5f,
    "BounceImpact round-trips");
Check(!CoopWireCodec.TryDecodeBounceImpact(CoopWireCodec.EncodeBounceImpact(new CoopBounceImpactMessage(1, 0, 99u, float.NaN, 0f)), out _),
    "NaN bounce position rejected");

var aidReqBytes = CoopWireCodec.EncodeAidRequest(new CoopAidRequestMessage(0, 1, 7u, 888u, "Tut_01"));
Check(CoopWireCodec.TryDecodeAidRequest(aidReqBytes, out var aidReqOut) &&
      aidReqOut.SenderId == 0 && aidReqOut.TargetId == 1 && aidReqOut.Sequence == 7u && aidReqOut.Scene == "Tut_01",
    "AidRequest round-trips");
var aidRepBytes = CoopWireCodec.EncodeAidReply(new CoopAidReplyMessage(1, 0, 7u, 888u, AidResult.Applied));
Check(CoopWireCodec.TryDecodeAidReply(aidRepBytes, out var aidRepOut) &&
      aidRepOut.ResponderId == 1 && aidRepOut.Result == AidResult.Applied,
    "AidReply round-trips");

var dartBytes = CoopWireCodec.EncodeDartDeclined(new CoopDartDeclinedMessage(1, 0, 444u));
Check(CoopWireCodec.TryDecodeDartDeclined(dartBytes, out var dartOut) && dartOut.PairToken == 444u,
    "DartDeclined round-trips");

var nudgeBytes = CoopWireCodec.EncodeCocoonNudge(new CoopCocoonNudgeMessage(0, CocoonNudgeKind.Hop));
Check(CoopWireCodec.TryDecodeCocoonNudge(nudgeBytes, out var nudgeOut) &&
      nudgeOut.PlayerId == 0 && nudgeOut.Kind == CocoonNudgeKind.Hop,
    "CocoonNudge round-trips");

var clashBytes = CoopWireCodec.EncodeFriendlyClash(new CoopFriendlyClashMessage(0, 3.5f, 1.25f, true, 4));
Check(CoopWireCodec.TryDecodeFriendlyClash(clashBytes, out var clashOut) &&
      clashOut.Precise && clashOut.Streak == 4,
    "FriendlyClashFx round-trips");

// 5. Host & client capability negotiation (0-indexed SSMP IDs + unilateral hibernation).
var ledger = new CoopHostCapabilityLedger(protocolVersion: 4);
ledger.StartSession(singleOff);
Check(ledger.RecordClientHello(0, 4, out bool m0) && m0, "Host player=0 v4 accepted");
Check(ledger.RecordClientHello(1, 4, out bool m1) && m1, "Guest player=1 v4 accepted");
Check(!ledger.RecordClientHello(2, 3, out bool m2) && !m2, "Older v3 guest rejected by v4 host");
Check(ledger.SnapshotReadyPeers().SequenceEqual(new ushort[] { 0, 1 }), "Ready peers sorted with player=0");
Check(ledger.RemovePeer(1) && ledger.ReadyPeerCount == 1 && ledger.IsPeerReady(0), "Remove peer 1 keeps host 0");

var clientHib = new CoopClientCapabilityState(localProtocolVersion: 4);
clientHib.OnConnected(10.0);
Check(clientHib.TickShouldSendHello(10.0), "Immediate hello");
Check(!clientHib.TickShouldSendHello(14.0) && clientHib.State == CoopSessionCapabilityState.HostMissingOrHibernating,
    "Unresponsive host triggers silent hibernation");

var clientOk = new CoopClientCapabilityState(localProtocolVersion: 4);
clientOk.OnConnected(0.0);
clientOk.OnHostSnapshot(new CoopHostSnapshotMessage(4, singleOff, new ushort[] { 0, 1 }));
Check(clientOk.IsInteractionActiveWith(0, 1) && clientOk.IsInteractionActiveWith(1, 0),
    "Host 0 and Guest 1 mutually interactive");
Check(!clientOk.IsInteractionActiveWith(0, 0) && !clientOk.IsInteractionActiveWith(0, 3),
    "Self and vanilla guest excluded");

// 6. Phase 1 #1: Friendly Needle Clash rules.
var clashTracker = new FriendlyClashTracker();
clashTracker.BeginFrame(1.0f);
var swA = clashTracker.Track(10, 100, true, 1.0f);
var swB = clashTracker.Track(20, 200, false, 1.05f);
Check(FriendlyClashTracker.AreFacing(swA, swB, 1.5f), "Facing swings with positive dx match");
Check(!FriendlyClashTracker.AreFacing(swA, swB, -1.5f), "Back-to-back swings rejected");
var beat1 = clashTracker.Touch(swA, swB, 1.06f);
Check(beat1.HasValue && beat1.Value.Precise && beat1.Value.Streak == 1, "Simultaneous clash is precise streak 1");
Check(!clashTracker.Touch(swA, swB, 1.07f).HasValue, "Duplicate contact on same swing pair suppressed");
clashTracker.BeginFrame(1.5f);
var swA2 = clashTracker.Track(10, 101, true, 1.5f);
var swB2 = clashTracker.Track(20, 201, false, 1.7f);
var beat2 = clashTracker.Touch(swA2, swB2, 1.72f);
Check(beat2.HasValue && !beat2.Value.Precise && beat2.Value.Streak == 2, "Second clash within 1.2s escalates streak");

// 7. Phase 1 #2: Needolin Duet range selector.
var duetSel = new DuetLinkSelector();
duetSel.Consider(0, 26f); // > 5^2
Check(!duetSel.Nearest.HasValue, "Out-of-range performer ignored");
duetSel.Consider(1, 16f);
duetSel.Consider(2, 4f);
Check(duetSel.Nearest == 2, "Nearest within 5u chosen");

// 8. Phase 1 #3: Cocoon Crawl & Rebirth rules.
Check(CocoonCrawlRules.ClampOffsetX(10f, 20f) == 15f, "Crawl clamps at +5u");
Check(CocoonCrawlRules.ClampOffsetX(10f, 1f) == 5f, "Crawl clamps at -5u");
Check(CocoonCrawlRules.EvaluateHopY(CocoonCrawlRules.HopDuration * 0.5f) > 0.35f, "Hop peaks at mid-duration");
Check(CocoonCrawlRules.EvaluateHopY(0f) == 0f && CocoonCrawlRules.EvaluateHopY(1f) == 0f, "Hop zero outside window");
Check(CocoonRebirthCurve.CanPose("Idle", 1.0f, 0.01f), "Idle near cocoon allows rebirth rise pose");
Check(!CocoonRebirthCurve.CanPose("Run", 1.0f, 0.01f), "Running disables rebirth rise pose");
Check(CocoonRebirthCurve.Pose(0.10f) is { Clip: "Airborne" }, "Early rebirth plays Airborne");
Check(CocoonRebirthCurve.Pose(0.32f) is { Clip: "Fall" }, "Mid rebirth plays Fall");
Check(CocoonRebirthCurve.Pose(0.45f) is { Clip: "Land" }, "Landing plays Land");

// 9. Phase 1 #4: Assist Heal payment & idempotent receipt.
var pay = new AidPaymentTracker();
pay.Record(12, 3);
Check(pay.Paid == 9 && !pay.Cancelled, "Records 9 silk paid");
Check(pay.Cancel() == 9 && pay.Cancelled && pay.Cancel() == 0, "Cancel refunds once");
var rec = new AidReceiptTracker();
int applyCalls = 0;
Check(rec.Answer(5, () => { applyCalls++; return true; }) == AidResult.Applied, "First seq 5 applied");
Check(rec.Answer(5, () => { applyCalls++; return true; }) == AidResult.Applied && applyCalls == 1, "Duplicate seq 5 idempotent");
Check(rec.Answer(4, () => { applyCalls++; return true; }) == AidResult.Declined && applyCalls == 1, "Stale seq 4 declined");
Check(AidReceiptTracker.RecoveryAmount(3, 5) == 2 && AidReceiptTracker.RecoveryAmount(4, 5) == 1 && AidReceiptTracker.RecoveryAmount(5, 5) == 0,
    "Recovery capped at min(2, missing)");

// 10. Phase 1 #5: Co-op Bounce ground/air brace + cooldown.
var braceIn = new BraceInputReader();
Check(braceIn.Read(1.0f, true, false, true, grounded: true, downPressed: true) == BraceStance.Ground, "Ground Coop+Down braces immediately");
Check(braceIn.Read(1.05f, true, false, true, grounded: false, downPressed: false) == BraceStance.Air, "Jumping while holding keeps air brace");
braceIn.Read(1.1f, false, false, true, false, false);
Check(braceIn.Read(2.0f, true, false, true, grounded: false, downPressed: false) == BraceStance.None, "Air hold requires 0.14s");
Check(braceIn.Read(2.15f, true, false, true, grounded: false, downPressed: false) == BraceStance.Air, "Air hold enters Air brace after 0.14s");

var bounceCd = new CoopBounceCooldown();
Check(bounceCd.Ready(1.0f) && bounceCd.TryUse(1.0f, false), "First bounce accepted");
Check(!bounceCd.Ready(1.1f), "Same strike cannot double-bounce");
bounceCd.EndStrike();
Check(!bounceCd.Ready(1.2f), "Within 0.30s cooldown blocked");
Check(bounceCd.Ready(1.31f) && bounceCd.TryUse(1.31f, false), "Bounce allowed again after 0.30s without landing");

// 11. Phase 1 #6: Tether handshake & straight-line route stepper.
var anchorTether = new TetherSessionState();
var riderTether = new TetherSessionState();
anchorTether.Offer(1, 500u);
Check(anchorTether.Mode == TetherMode.Offer && anchorTether.Peer == 1, "Anchor offers tether");
Check(riderTether.Accept(0, anchorTether.Signal, 600u) && riderTether.Mode == TetherMode.Request, "Rider accepts offer");
Check(anchorTether.Grant(1, riderTether.Signal) && anchorTether.Mode == TetherMode.Anchor, "Anchor grants pull");
Check(riderTether.BeginPull(0, anchorTether.Signal) && riderTether.Mode == TetherMode.Pull, "Rider begins pull");
Check(anchorTether.Matches(1, riderTether.Signal) && riderTether.Matches(0, anchorTether.Signal), "Both sides match during pull");

var route = new TetherRouteStepper(new Vector2(0f, 0f), new Vector2(10f, 5f));
var pos = new Vector2(0f, 0f);
PullStep lastStep = PullStep.Moving;
for (int i = 0; i < 120 && lastStep == PullStep.Moving; i++)
{
    lastStep = route.Step(pos, i * 0.02f, 0.02f, out pos);
}
Check(lastStep == PullStep.Arrived, "Unobstructed straight-line pull arrives cleanly");
var blockedRoute = new TetherRouteStepper(new Vector2(0f, 0f), new Vector2(10f, 0f));
PullStep blockedStep = PullStep.Moving;
for (int i = 0; i < 40 && blockedStep == PullStep.Moving; i++)
    blockedStep = blockedRoute.Step(new Vector2(0f, 0f), i * 0.02f, 0.02f, out _);
Check(blockedStep == PullStep.Blocked, "Wall-stalled tether releases cleanly");

// 12. Phase 1 #7: Carry grab/ride/throw + SharpDart funding/refund + Tether-to-Carry catch!
var carrierSession = new CarrySessionState();
var riderSession = new CarrySessionState();
Check(carrierSession.Grab(1, 700u, 1.0f), "Carrier grabs peer 1");
var initialGrabSignal = carrierSession.Signal;
Check(riderSession.Ride(0, initialGrabSignal, 800u, 1.05f, canSharpDart: true), "Rider enters Riding");
// Rider MUST tolerate Carrier's in-flight Grab signal (PairToken=0) while waiting for Carrying ACK within lease!
Check(riderSession.Advance(0, initialGrabSignal, 1.10f) && riderSession.Mode == CarryMode.Riding,
    "Rider stays Riding while awaiting Carrier Grab->Carrying ACK within lease");
Check(!riderSession.Advance(0, initialGrabSignal, 1.90f),
    "Rider times out if Carrier never advances past Grab within lease");
Check(carrierSession.Advance(1, riderSession.Signal, 1.1f) && carrierSession.Mode == CarryMode.Carrying, "Carrier advances to Carrying");
Check(riderSession.Advance(0, carrierSession.Signal, 1.15f) && riderSession.Mode == CarryMode.Riding, "Rider stays Riding");
Check(!riderSession.Advance(0, initialGrabSignal, 1.20f),
    "Once Carrying is acknowledged (lease cleared), stale Grab signal is rejected");
carrierSession.RequestThrow(facingRight: true, 2.0f);
Check(carrierSession.Mode == CarryMode.ThrowRight, "Carrier enters ThrowRight");
carrierSession.FundSharpDartThrow(1, riderSession.Signal, () => 4);
Check(carrierSession.Signal.SharpDart, "Carrier funds SharpDart throw");
Check(riderSession.TakeThrowDirection(0, carrierSession.Signal) == 1, "Rider receives +1 throw direction");
Check(carrierSession.ConsumeDeclinedDartRefund(1, 800u) == 4 && carrierSession.ConsumeDeclinedDartRefund(1, 800u) == 0,
    "Declined SharpDart refunds carrier silk once");

// Seamless Tether-to-Carry catch handoff!
var catchRider = new CarrySessionState();
var catchCarrier = new CarrySessionState();
Check(catchRider.RideFromPull(riderTether, 0, anchorTether.Signal, 3.0f, true), "Rider transitions from Tether Pull to Carry Riding");
Check(catchCarrier.CatchFromPull(anchorTether, 1, catchRider.Signal), "Anchor catches Rider directly into Carrying");
Check(catchCarrier.Mode == CarryMode.Carrying && catchRider.Mode == CarryMode.Riding, "Tether-to-Carry handoff linked");

// 13. Phase 2 Wire Codecs (CrossSilkHit, SilkSnare, Guard, PerfectParry, TwinBind, TwinCocoon).
var silkHitBytes = CoopWireCodec.EncodeCrossSilkHit(new CoopCrossSilkHitMessage(0, 555u, 4.5f, 2.25f));
Check(CoopWireCodec.TryDecodeCrossSilkHit(silkHitBytes, out var silkHitOut) &&
      silkHitOut.LinkToken == 555u && silkHitOut.X == 4.5f && silkHitOut.Y == 2.25f,
    "CrossSilkHitFx round-trips");
Check(!CoopWireCodec.TryDecodeCrossSilkHit(CoopWireCodec.EncodeCrossSilkHit(new CoopCrossSilkHitMessage(0, 0u, 1f, 1f)), out _),
    "Zero linkToken CrossSilkHit rejected");

var snareIn = new CoopSilkSnareMessage(SilkSnareAction.Capture, 0, 42u, 555u, 1f, 2f, 5f, 2f, 3f, 6f, 1f, 5f, 0.15f, false, "Enemies/Flyer");
var snareBytes = CoopWireCodec.EncodeSilkSnare(snareIn);
Check(CoopWireCodec.TryDecodeSilkSnare(snareBytes, out var snareOut) &&
      snareOut.Action == SilkSnareAction.Capture && snareOut.SnareId == 42u && snareOut.Depth == 5f && snareOut.EnemyPath == "Enemies/Flyer",
    "SilkSnareEvent round-trips");

var guardBytes = CoopWireCodec.EncodeGuardPacket(new CoopGuardPacketMessage(CoopGuardKind.SelfBlocked, 0, 1, 9u, 555u, 2));
Check(CoopWireCodec.TryDecodeGuardPacket(guardBytes, out var guardOut) &&
      guardOut.Kind == CoopGuardKind.SelfBlocked && guardOut.LinkToken == 555u && guardOut.HitSide == 2,
    "GuardPacket round-trips");
Check(!CoopWireCodec.TryDecodeGuardPacket(CoopWireCodec.EncodeGuardPacket(new CoopGuardPacketMessage(CoopGuardKind.SelfGuard, 0, 1, 9u, 0u, 0)), out _),
    "SelfGuard without linkToken rejected");

var parryRepBytes = CoopWireCodec.EncodePerfectParryReport(new CoopPerfectParryReportMessage(1, 7u, 10f, 3f, "Tut_01", "Enemies/Moss"));
Check(CoopWireCodec.TryDecodePerfectParryReport(parryRepBytes, out var parryRepOut) &&
      parryRepOut.Scene == "Tut_01" && parryRepOut.EnemyPath == "Enemies/Moss",
    "PerfectParryReport round-trips");
var parryRewBytes = CoopWireCodec.EncodePerfectParryReward(new CoopPerfectParryRewardMessage(0, 1, 3u, 7u, 10f, 3f, "Enemies/Moss"));
Check(CoopWireCodec.TryDecodePerfectParryReward(parryRewBytes, out var parryRewOut) &&
      parryRewOut.FirstPeer == 0 && parryRewOut.SecondPeer == 1 && parryRewOut.SecondSerial == 7u,
    "PerfectParryReward round-trips");

var twinBindBytes = CoopWireCodec.EncodeTwinBind(new CoopTwinBindMessage(TwinBindAction.ClaimShield, 1, 11u, 88u, 2f, 3f, "Tut_01"));
Check(CoopWireCodec.TryDecodeTwinBind(twinBindBytes, out var twinBindOut) &&
      twinBindOut.Action == TwinBindAction.ClaimShield && twinBindOut.Token == 88u && twinBindOut.Scene == "Tut_01",
    "TwinBindEvent round-trips");
var twinSnapIn = new TwinCocoonSnapshot(TwinCocoonPhase.Burst, 88u, 0, 1, 10u, 11u, 3, 1, 1f, 2f, 4f, 2f);
var twinSnapBytes = CoopWireCodec.EncodeTwinCocoon(twinSnapIn);
Check(CoopWireCodec.TryDecodeTwinCocoon(twinSnapBytes, out var twinSnapOut) &&
      twinSnapOut.Phase == TwinCocoonPhase.Burst && twinSnapOut.Mask == 3 && twinSnapOut.BrokenSide == 1,
    "TwinCocoonState round-trips");

// 14. Phase 2 #1: Cross Silk handshake, cut input, cooldown, and Wing-Bind Slam / Pogo timeline.
var csHost = new CrossSilkSessionState();
var csGuest = new CrossSilkSessionState();
csHost.Offer(1, 100u);
Check(csHost.Signal.IsOffer && !csHost.Joined, "Host opens Cross Silk offer");
Check(csGuest.Advance(1, 0, csHost.Signal, 0.05f, () => 200u) && csGuest.Signal.IsLive && !csGuest.Joined,
    "Guest answers offer into half-live");
Check(csHost.Advance(0, 1, csGuest.Signal, 0.05f, () => 999u) && csHost.Joined && csHost.Signal.IsLeader,
    "Host joins Cross Silk as deterministic leader (100 < 200)");
Check(csGuest.Advance(1, 0, csHost.Signal, 0.05f, () => 999u) && csGuest.Joined && !csGuest.Signal.IsLeader,
    "Guest completes Cross Silk join");
Check(csHost.GuardLinkToken(1) == 100u && csGuest.GuardLinkToken(0) == 100u,
    "Both peers agree on canonical guard link token");
Check(!csHost.CutPressed(true, held: true, pressed: true), "Initial held Coop does not cut immediately");
Check(!csHost.CutPressed(true, held: false, pressed: false), "Releasing Coop arms cut");
Check(csHost.CutPressed(true, held: true, pressed: true), "Fresh Coop press cuts Cross Silk");

var contactCd = new SilkContactCooldown();
Check(contactCd.Enter(501, 1.0f), "First touch enters");
Check(!contactCd.Enter(501, 1.0f), "Same-frame touch ignored");
contactCd.EndFrame();
Check(!contactCd.Enter(501, 1.02f), "Continuous overlap while inside ignored");
contactCd.EndFrame();
contactCd.EndFrame(); // Left segment
Check(!contactCd.Enter(501, 1.50f), "Re-entry within 0.65s cooldown blocked");
contactCd.EndFrame();
Check(!contactCd.Enter(501, 1.66f), "Staying touching across 0.65s still requires leaving and re-entering");
contactCd.EndFrame();
contactCd.EndFrame(); // Left segment completely
Check(contactCd.Enter(501, 1.66f), "Re-entry after leaving and 0.65s cooldown allowed");

Check(SilkSnareRules.Damage(2.5f, false) == 5 && SilkSnareRules.ShockwaveRadius(2.5f, false) == 0f, "Tier 1 (<3u): 5 dmg, 0u wave");
Check(SilkSnareRules.Damage(4.5f, false) == 10 && SilkSnareRules.ShockwaveRadius(4.5f, false) == 2f, "Tier 2 (3-6u): 10 dmg, 2u wave");
Check(SilkSnareRules.Damage(7.0f, false) == 20 && SilkSnareRules.ShockwaveRadius(7.0f, false) == 3f, "Tier 3 (>=6u): 20 dmg, 3u wave");
Check(SilkSnareRules.Damage(7.0f, true) == 40 && SilkSnareRules.ShockwaveRadius(7.0f, true) == 4f && SilkSnareRules.ShockwaveDamage(7.0f, true) == 20,
    "Pogo plunge doubles damage (40), widens shockwave to 4u, 50% splash (20)");
Check(SilkSnareRules.NearSegment(0, 0, 10, 0, 5, 2, 2.5f) && !SilkSnareRules.NearSegment(0, 0, 10, 0, 5, 4, 2.5f),
    "Segment distance helper accurate");

var fall = new SilkFallTimeline(6.0f);
Check(fall.CanStrike(0.2f, remote: false) && fall.Plunge(0.2f), "Pogo within 0.4s hover plunges immediately");
Check(fall.Plunging && fall.Hold == SilkSnareRules.PlungeHold && !fall.Plunge(0.25f), "Plunge extends hold to 2.0s and cannot double-plunge");
Check(fall.Land(fall.Touchdown + 0.01f) && fall.Landed, "Fall lands at Touchdown");

var sweep = new SilkSnareSweepLedger();
Check(sweep.TryCapture(100u, 1, 1.0f, false, out _) &&
      sweep.TryCapture(100u, 2, 1.05f, false, out _) &&
      sweep.TryCapture(100u, 3, 1.10f, false, out _) &&
      !sweep.TryCapture(100u, 4, 1.15f, false, out _),
    "Cross Silk sweep caps multi-catch at 3 flyers per 0.2s window");
Check(sweep.TryCapture(100u, 4, 1.25f, false, out _), "New sweep opens after 0.2s window");

// 15. Phase 2 #2: Co-op Guard, Upstream Unreleased invuln-move fix, and Dual Perfect Parry.
object dummyHit = new();
Check(!new EnemyHitCheck(dummyHit).Avoided, "Normal enemy hit not avoided");
Check(new EnemyHitCheck(dummyHit, shadowDashing: true).Avoided, "Shadow dash avoids hit (never consumes shield)");
Check(new EnemyHitCheck(dummyHit, body: false, evading: true).Avoided, "Scuttle evade avoids non-body attack");
Check(!new EnemyHitCheck(dummyHit, body: true, evading: true).Avoided, "Scuttle evade does not avoid body contact");
Check(new EnemyHitCheck(dummyHit, body: true, whipLashing: true).Avoided, "Whip-lash avoids body contact");
Check(new EnemyHitCheck(dummyHit, downspikeSteps: 2, noBounceCooldown: false).Avoided, "Pogo invuln avoids hit (never consumes shield)");
Check(!new EnemyHitCheck(dummyHit, downspikeSteps: 2, noBounceCooldown: true).Avoided, "noBounceCooldown attack ignores pogo invuln");

Check(GuardTargetSelector.PreferSelf(2, 0, 3, 0), "Linked guard prioritizes lower HP+Blue (self 2 < partner 3)");
Check(!GuardTargetSelector.PreferSelf(2, 2, 3, 0), "Blue masks count toward HP priority (self 2+2=4 >= partner 3)");

var guardLedger = new SharedGuardLedger();
var baseOffer = new GuardOfferData(0, 1u, 1.0f, 0u);
Check(guardLedger.ReceiveOffer(baseOffer, 1.0f) && guardLedger.Active is { Offer.Duration: 0.8f }, "Unlinked guard lasts 0.8s");
Check(guardLedger.Consume(1.5f, out var consumed) && consumed == baseOffer && !guardLedger.Active.HasValue, "Guard consumes once");
var linkedOffer1 = new GuardOfferData(0, 2u, 2.0f, 100u);
Check(guardLedger.ProtectSelf(linkedOffer1, 2.0f) && guardLedger.Active is { Self: true, Offer.Duration: 1.0f }, "Linked self-guard lasts 1.0s");
Check(guardLedger.Consume(2.5f, out _), "Linked self-guard consumes on hit");
Check(!guardLedger.ProtectSelf(new GuardOfferData(0, 3u, 3.0f, 100u), 3.0f), "Linked guard respects 2.0s cooldown");
Check(guardLedger.ProtectSelf(new GuardOfferData(0, 4u, 4.1f, 100u), 4.1f), "Linked guard allowed after 2.0s cooldown");

var parryMatcher = new PerfectParryMatcher();
var pA = new PerfectParryContact(0, 1u, "Tut_01|Boss", 1f, 2f, 10.0f);
var pB = new PerfectParryContact(1, 1u, "Tut_01|Boss", 1f, 2f, 10.25f);
Check(!parryMatcher.TryMatch(pA, 10.0f, (_, _) => true).HasValue, "First parry waits in 0.30s window");
var pairMatch = parryMatcher.TryMatch(pB, 10.25f, (_, _) => true);
Check(pairMatch.HasValue && pairMatch.Value.First.PeerId == 0 && pairMatch.Value.Second.PeerId == 1,
    "Second parry within 0.30s on same enemy matches");
Check(!parryMatcher.TryMatch(new PerfectParryContact(1, 2u, "Tut_01|Boss", 1f, 2f, 10.60f), 10.60f, (_, _) => true).HasValue,
    "Unpaired parry beyond 0.30s does not falsely match");

// 16. Phase 2 #3: Twin Cocoon overlapping self-Bind, concurrent single-shield claim, invuln-move fix, blue-health overflow.
var twinHost = new TwinCocoonHostCoordinator();
var e1 = twinHost.OnBindEvent(0, TwinBindAction.Start, 1u, 0u, "Tut_01", 0f, 0f, 1.0f, (_, _) => true);
Check(e1.Count == 0, "Single Bind does not form Twin Cocoon");
var eCrossScene = twinHost.OnBindEvent(1, TwinBindAction.Start, 1u, 0u, "Tut_02", 0f, 0f, 1.1f, (_, _) => true);
Check(eCrossScene.Count == 0, "Different scenes never pair for Twin Cocoon");
var e2 = twinHost.OnBindEvent(2, TwinBindAction.Start, 1u, 0u, "Tut_01", 4f, 0f, 1.2f, (_, _) => true);
Check(e2.Count == 1 && e2[0].Phase == TwinCocoonPhase.Live && e2[0].Mask == 0, "Overlapping Binds within 6u same scene form Live Twin Cocoon");
uint cocoonToken = e2[0].Token;

// Concurrent shield claims from both peers -> strictly ONE winner!
var claimA = twinHost.OnBindEvent(0, TwinBindAction.ClaimShield, 1u, cocoonToken, "Tut_01", 0f, 0f, 1.5f, (_, _) => true);
var claimB = twinHost.OnBindEvent(2, TwinBindAction.ClaimShield, 1u, cocoonToken, "Tut_01", 4f, 0f, 1.51f, (_, _) => true);
Check(claimA.Count == 1 && claimA[0].ResolveClaimResult(cocoonToken, 1u, 1) == true, "First concurrent shield claimant approved");
Check(claimB.Count == 1 && claimB[0].ResolveClaimResult(cocoonToken, 1u, 2) == false, "Second concurrent shield claimant rejected (strict single-use)");

// Dual completion with peer 0 at full HP -> peer 2 receives blue-health overflow (Mask = 2).
var h1 = twinHost.OnBindEvent(0, TwinBindAction.HealFull, 1u, 0u, "Tut_01", 0f, 0f, 2.0f, (_, _) => true);
Check(h1.Count == 0, "First HealFull waits for partner");
var h2 = twinHost.OnBindEvent(2, TwinBindAction.Heal, 1u, 0u, "Tut_01", 4f, 0f, 2.1f, (_, _) => true);
Check(h2.Count == 1 && h2[0].Phase == TwinCocoonPhase.Burst && h2[0].Mask == 2 && h2[0].BrokenSide == 1,
    "Dual completion emits Burst with blue overflow mask for partner and preserves BrokenSide");

// Client-side TwinCocoon invuln-move guard + bonus calculation.
var twinClient = new TwinCocoonClientState();
twinClient.Start(5u);
twinClient.Arm(5u, protectedHere: true);
Check(!twinClient.Block(new EnemyHitCheck(dummyHit, shadowDashing: true), 1.0f, true, out bool spentDodge) && !spentDodge && twinClient.ShieldSerial == 5u,
    "Shadow dash does NOT consume Twin Cocoon shared shield");
Check(twinClient.Block(new EnemyHitCheck(dummyHit), 1.1f, true, out bool spentReal) && spentReal && twinClient.ShieldSerial == 0u,
    "Real enemy hit consumes Twin Cocoon shared shield once");
Check(twinClient.Block(new EnemyHitCheck(dummyHit), 1.15f, true, out bool spentDup) && !spentDup,
    "Same-contact 0.12s debounce blocks multi-frame contact without double-spending");
Check(twinClient.Finish(skipped: false, healthBefore: 3, healthAfter: 4, maxHealth: 5, now: 2.0f) == TwinBindAction.Heal,
    "Non-full finish emits Heal");
var bonus = twinClient.End(5u, success: true, receiveBlue: true, health: 4, maxHealth: 5, now: 2.2f);
Check(bonus.ExtraMask && bonus.BlueHealth, "Injured recipient receives +1 mask AND partner's +1 blue health overflow");

// 17. Phase 3 Wire Codecs (ComboInput, ComboShow variants, StormEchoNotice, StormContact, StormGuardReport, RuneBlastReport, PaleNailContact).
int[] validSpear = { SpearFlightRules.Pack(20, 2000), SpearFlightRules.Pack(60, 6000), 0 };
var comboIn = new CoopComboInputMessage(1, "Tut_01", new ComboInputData(
    ComboAction.Silk, 12u, 0f, new Vector2(3.5f, 4.25f), true,
    ComboSkillFlavor.Spear, 777u, 0.25f, validSpear));
var comboInBytes = CoopWireCodec.EncodeComboInput(comboIn);
Check(CoopWireCodec.TryDecodeComboInput(comboInBytes, out var comboInOut) &&
      comboInOut.SenderId == 1 && comboInOut.Scene == "Tut_01" &&
      comboInOut.Input.IsSpear && comboInOut.Input.LinkToken == 777u &&
      comboInOut.Input.EchoDelay is { } ed && MathF.Abs(ed - 0.25f) < 0.001f &&
      comboInOut.Input.SpearSamples!.SequenceEqual(validSpear),
    "ComboInput with spear samples & echoDelay round-trips");
Check(!CoopWireCodec.TryDecodeComboInput(CoopWireCodec.EncodeComboInput(new CoopComboInputMessage(1, "Tut_01",
      new ComboInputData(ComboAction.Silk, 12u, 0f, Vector2.Zero, true, ComboSkillFlavor.Spear, 0u, 0.9f, validSpear))), out _),
    "ComboInput with echoDelay > EchoGrace rejected");

var lanceShowIn = new ComboShowData(
    44u, 3u, ComboForm.Lance, ComboPhase.Live, 0, 0, 1, 10u, 20u,
    new Vector2(0f, 1f), new Vector2(5f, 2f), new Vector2(2.5f, 1f), new Vector2(20f, 3f),
    SpiralLanceRules.Radius, SpiralLanceRules.Lifetime, fromEcho: true, echoBeat: true,
    lance: new LanceStateData(19.5f, locked: true, solid: false, age: 0.2f, inserted: 0.15f, pin: 8f, pulse: 0.2f, steps: 2, released: 0f, hasPass: true, pass: new Vector2(7f, 2f)));
Check(CoopWireCodec.TryDecodeComboShow(CoopWireCodec.EncodeComboShow(lanceShowIn), out var lanceShowOut) &&
      lanceShowOut.Form == ComboForm.Lance && lanceShowOut.FromEcho && lanceShowOut.EchoBeat &&
      lanceShowOut.Lance.Steps == 2 && lanceShowOut.Lance.HasPass && lanceShowOut.Lance.Locked,
    "ComboShow Lance variant round-trips");

var guardShowIn = new ComboShowData(
    45u, 2u, ComboForm.StormGuard, ComboPhase.Burst, 1, 0, 1, 11u, 21u,
    Vector2.Zero, Vector2.One, Vector2.UnitX, Vector2.UnitY, 2.5f, StormGuardRules.BurstTime, guardBeat: StormGuardRules.Catch);
Check(CoopWireCodec.TryDecodeComboShow(CoopWireCodec.EncodeComboShow(guardShowIn), out var guardShowOut) &&
      guardShowOut.Form == ComboForm.StormGuard && guardShowOut.GuardBeat == StormGuardRules.Catch,
    "ComboShow StormGuard variant round-trips");

var runePointsIn = new[] { new RunePointData(new Vector2(2f, 3f), 0.15f), new RunePointData(new Vector2(-2f, 4f), 0.35f) };
var runeShowIn = new ComboShowData(
    46u, 4u, ComboForm.RuneSurge, ComboPhase.Burst, 1, 0, 1, 12u, 22u,
    Vector2.Zero, Vector2.One, new Vector2(1.0f, 0f), Vector2.Zero, RuneSurgeRules.Range, RuneSurgeRules.Duration, runes: runePointsIn);
Check(CoopWireCodec.TryDecodeComboShow(CoopWireCodec.EncodeComboShow(runeShowIn), out var runeShowOut) &&
      runeShowOut.Runes is { Length: 2 } && MathF.Abs(runeShowOut.Runes[1].Point.X - (-2f)) < 0.001f,
    "ComboShow RuneSurge variant round-trips");

var stitchShowIn = new ComboShowData(
    47u, 1u, ComboForm.DoubleStitch, ComboPhase.Burst, 0, 1, 0, 13u, 23u,
    Vector2.Zero, Vector2.One, Vector2.UnitX, Vector2.UnitY, DoubleStitchRules.Radius, DoubleStitchRules.Fade, stitchIndex: 3, stitchTarget: 999);
Check(CoopWireCodec.TryDecodeComboShow(CoopWireCodec.EncodeComboShow(stitchShowIn), out var stitchShowOut) &&
      stitchShowOut.StitchIndex == 3 && stitchShowOut.StitchTarget == 999,
    "ComboShow DoubleStitch variant round-trips");

var echoNoticeBytes = CoopWireCodec.EncodeStormEchoNotice(new CoopStormEchoNoticeMessage(0, 7u, opening: false, 5.5f, -2.5f));
Check(CoopWireCodec.TryDecodeStormEchoNotice(echoNoticeBytes, out var echoNoticeOut) &&
      echoNoticeOut.OwnerId == 0 && !echoNoticeOut.Opening && echoNoticeOut.X == 5.5f,
    "StormEchoNotice round-trips");

var contactFxBytes = CoopWireCodec.EncodeStormContact(new CoopStormContactMessage(44u, 9u, 1.25f, 3.75f));
Check(CoopWireCodec.TryDecodeStormContact(contactFxBytes, out var contactFxOut) &&
      contactFxOut.Token == 44u && contactFxOut.Revision == 9u && contactFxOut.Y == 3.75f,
    "StormContactFx round-trips");

var guardRepBytes = CoopWireCodec.EncodeStormGuardReport(new CoopStormGuardReportMessage(0, 45u, 11u, StormGuardSignal.Contact, 2f, 3f, "Enemies/Bug"));
Check(CoopWireCodec.TryDecodeStormGuardReport(guardRepBytes, out var guardRepOut) &&
      guardRepOut.Signal == StormGuardSignal.Contact && guardRepOut.EnemyPath == "Enemies/Bug",
    "StormGuardReport round-trips");

var runeRepBytes = CoopWireCodec.EncodeRuneBlastReport(new CoopRuneBlastReportMessage(1, 46u, 22u, runePointsIn));
Check(CoopWireCodec.TryDecodeRuneBlastReport(runeRepBytes, out var runeRepOut) &&
      runeRepOut.Points.Length == 2 && runeRepOut.Token == 46u,
    "RuneBlastReport round-trips");

var nailRepBytes = CoopWireCodec.EncodePaleNailContact(new CoopPaleNailContactMessage(1, "Tut_01",
    new NailContactData(31u, 2, new Vector2(4f, 1f), new Vector2(1f, 0f), "Enemies/Knight")));
Check(CoopWireCodec.TryDecodePaleNailContact(nailRepBytes, out var nailRepOut) &&
      nailRepOut.Contact.Index == 2 && nailRepOut.Contact.EnemyPath == "Enemies/Knight",
    "PaleNailContact round-trips");
Check(!CoopWireCodec.TryDecodePaleNailContact(CoopWireCodec.EncodePaleNailContact(new CoopPaleNailContactMessage(1, "Tut_01",
      new NailContactData(31u, 2, Vector2.Zero, new Vector2(3f, 0f), "Enemies/Knight"))), out _),
    "PaleNailContact with non-unit direction rejected");

// 18. Phase 3 #1: Twin Storm (<= 6u), Storm Corridor (> 6u), Extend, FinalWave, Storm Echo, & Cross-Scene isolation.
var comboEngine = new SilkComboEngine();
Check(comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Storm, 1u, 0f, new Vector2(0f, 0f), true), 1.0f),
    "Peer 0 storm accepted");
Check(comboEngine.Accept(1, "Tut_02", new ComboInputData(ComboAction.Storm, 1u, 0f, new Vector2(1f, 0f), false), 1.1f),
    "Peer 1 cross-scene storm accepted");
Check(!comboEngine.Match(1.1f, true, (_, _) => ComboLink.Free).HasValue,
    "Different scenes never form Twin Storm");

Check(comboEngine.Accept(2, "Tut_01", new ComboInputData(ComboAction.Storm, 1u, 0f, new Vector2(4f, 0f), false), 1.15f),
    "Peer 2 same-scene storm accepted");
var twinPair = comboEngine.Match(1.15f, true, (_, _) => ComboLink.Free);
Check(twinPair.HasValue && twinPair.Value.Form == ComboForm.Storm && !twinPair.Value.EchoTwin,
    "Two storms within 6u form Twin Storm");
Check(comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Extend, 1u, 0f, Vector2.Zero, true), 1.5f) &&
      comboEngine.Accept(2, "Tut_01", new ComboInputData(ComboAction.Extend, 1u, 0f, new Vector2(4f, 0f), false), 1.7f) &&
      twinPair!.Value.Grow,
    "Synchronized Extend within 0.5s grows Twin Storm");
Check(MathF.Abs(StormMotionTracker.ExtendVortex(6.0f) - 6.75f) < 0.001f &&
      MathF.Abs(StormMotionTracker.ExtendVortex(8.0f) - 8.25f) < 0.001f &&
      MathF.Abs(StormMotionTracker.ExtendCorridor(1.65f) - 2.13f) < 0.001f &&
      MathF.Abs(StormMotionTracker.ExtendCorridor(2.6f) - 2.7f) < 0.001f,
    "Twin Storm caps at 8.25u (+0.75) and Corridor caps at 2.7u (+0.48)");
Check(comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.StormEnd, 1u, 0f, Vector2.Zero, true), 2.0f) &&
      comboEngine.Accept(2, "Tut_01", new ComboInputData(ComboAction.StormEnd, 1u, 0f, new Vector2(4f, 0f), false), 2.2f) &&
      twinPair!.Value.FinalWave,
    "Ending both live storms within 0.30s triggers FinalWave");

// Storm Corridor (> 6u apart).
comboEngine.Clear();
comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Storm, 2u, 0f, new Vector2(0f, 0f), true), 5.0f);
comboEngine.Accept(1, "Tut_01", new ComboInputData(ComboAction.Storm, 2u, 0f, new Vector2(9f, 0f), false), 5.1f);
var corridorPair = comboEngine.Match(5.1f, true, (_, _) => ComboLink.Free);
Check(corridorPair.HasValue && corridorPair.Value.Form == ComboForm.Corridor,
    "Two storms > 6u apart form Storm Corridor");

// Storm Echo (0.8s + 0.45s windup grace -> Echo Twin lasting 0.46s with no FinalWave).
comboEngine.Clear();
comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Storm, 3u, 0f, new Vector2(0f, 0f), true), 10.0f);
comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.StormEnd, 3u, 0f, new Vector2(1f, 0f), true), 11.0f);
// Peer 1 begins windup at 11.7s (< 11.8s echo expiry) and completes at 12.0s (echoDelay = 0.3s <= 0.45s grace).
comboEngine.Accept(1, "Tut_01", new ComboInputData(ComboAction.Storm, 3u, 0f, new Vector2(4f, 0f), false, echoDelay: 0.3f), 12.0f);
var echoPair = comboEngine.Match(12.0f, true, (_, _) => ComboLink.Free);
Check(echoPair.HasValue && echoPair.Value.Form == ComboForm.Storm && echoPair.Value.EchoTwin &&
      !echoPair.Value.FinalWave && !echoPair.Value.FoldEcho(0.2f) && echoPair.Value.FoldEcho(0.46f),
    "Storm Echo within 0.8s+0.45s grace forms 0.46s Echo Twin without FinalWave");
var echoClock = new StormEchoClock();
var echoShowSample = new ComboShowData(1u, 1u, ComboForm.Storm, ComboPhase.Live, 0, 0, 1, 1u, 2u, Vector2.Zero, Vector2.One, default, default, 6f, 2f);
Check(echoClock.Grant(echoShowSample, 10f) && !echoClock.Grant(echoShowSample, 11f),
    "StormEchoClock grants resonance beat once per 4s cooldown");

// 19. Phase 3 #2: Pierce (穿云破阵) & PierceSpinTracker (2 / 2 / 3 dmg capped at 3 hits).
comboEngine.Clear();
comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Storm, 4u, 0f, new Vector2(5f, 0f), true), 20.0f);
comboEngine.Accept(1, "Tut_01", new ComboInputData(ComboAction.Dart, 4u, 0f, new Vector2(0f, 0f), true), 20.1f);
comboEngine.Accept(1, "Tut_01", new ComboInputData(ComboAction.DartEnd, 4u, 0f, new Vector2(10f, 0f), true), 20.3f);
var piercePair = comboEngine.Match(20.3f, true, (_, _) => ComboLink.Free);
Check(piercePair.HasValue && piercePair.Value.Form == ComboForm.Pierce && MathF.Abs(piercePair.Value.Entry.X - 2.5f) < 0.01f,
    "SharpDart crossing Thread Storm forms Pierce at exact storm boundary (x=2.5)");
var spinTracker = new PierceSpinTracker();
Check(spinTracker.Damage(77, 0.05f) == 2, "Pierce spin hit 1 deals 2 dmg");
spinTracker.Confirm(77, 0.05f);
Check(spinTracker.Damage(77, 0.10f) == 0, "Pierce spin enforces 0.135s hit interval");
Check(spinTracker.Damage(77, 0.20f) == 2, "Pierce spin hit 2 deals 2 dmg");
spinTracker.Confirm(77, 0.20f);
Check(spinTracker.Damage(77, 0.35f) == 3, "Pierce spin hit 3 deals 3 dmg");
spinTracker.Confirm(77, 0.35f);
Check(spinTracker.Damage(77, 0.50f) == 0, "Pierce spin caps at 3 hits");

// 20. Phase 3 #3: Spiral Lance (贯天螺旋矛) — SpearFlightRules + 4-tick drill damage sum == power.
comboEngine.Clear();
comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Storm, 5u, 0f, new Vector2(5f, 1f), true), 30.0f);
comboEngine.Accept(1, "Tut_01", new ComboInputData(ComboAction.Silk, 5u, 0f, new Vector2(0f, 1f), true,
    ComboSkillFlavor.Spear, spearSamples: new[] { SpearFlightRules.Pack(20, 3000), SpearFlightRules.Pack(60, 8000), 0 }), 30.1f);
var lancePair = comboEngine.Match(30.1f, true, (_, _) => ComboLink.Free);
Check(lancePair.HasValue && lancePair.Value.Form == ComboForm.Lance,
    "Silkspear passing through Thread Storm forms Spiral Lance");
int lancePower = 33;
int lanceSum = SpiralLanceRules.Damage(lancePower, 0) + SpiralLanceRules.Damage(lancePower, 1) +
               SpiralLanceRules.Damage(lancePower, 2) + SpiralLanceRules.Damage(lancePower, 3);
Check(lanceSum == lancePower && SpiralLanceRules.Damage(lancePower, 0) == 8 && SpiralLanceRules.Damage(lancePower, 3) == 15,
    "Spiral Lance 4-tick drill (8+5+5+15) equals total power (33)");
var lanceSt = new LanceStateData(19.5f, locked: true, solid: false);
lanceSt = lanceSt.Strike(0.15f, 8.0f);
Check(lanceSt.Drilling && lanceSt.Steps == 1 && !lanceSt.Due(0.18f) && lanceSt.Due(0.20f),
    "Spiral Lance drills every 0.05s");
lanceSt = lanceSt.Strike(0.20f, 8.0f).Strike(0.25f, 8.0f).Strike(0.30f, 8.0f);
Check(!lanceSt.Drilling && lanceSt.Steps == 4 && lanceSt.Released > 0f,
    "Spiral Lance releases cleanly on 4th pierce-out hit");

// 21. Phase 3 #4: Storm Guard (风暴共御) — 0.8s window, Clash->Confirmed->Slash->Catch, 4/4/10 follow-up cuts.
comboEngine.Clear();
comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Storm, 6u, 0f, new Vector2(0f, 0f), true), 40.0f);
comboEngine.Accept(1, "Tut_01", new ComboInputData(ComboAction.Silk, 6u, 0f, new Vector2(4f, 0f), false, ComboSkillFlavor.Stitch), 40.1f);
var guardPair = comboEngine.Match(40.1f, true, (_, _) => ComboLink.Free);
Check(guardPair.HasValue && guardPair.Value.Form == ComboForm.StormGuard,
    "Cross Stitch alongside Thread Storm within 6u forms Storm Guard");
var liveGuard = new ComboShowData(60u, 1u, ComboForm.StormGuard, ComboPhase.Live, 0, 0, 1, 6u, 6u,
    Vector2.Zero, new Vector2(4f, 0f), default, default, 2.5f, StormGuardRules.Window);
var clashed = StormGuardRules.Counter(liveGuard, senderId: 0, serial: 6u, age: 0.3f, new Vector2(1f, 0f), new Vector2(2f, 0f));
Check(clashed.HasValue && clashed.Value.Mask == 1 && clashed.Value.GuardBeat == StormGuardRules.Clash &&
      StormGuardRules.ShieldResult(clashed.Value) == null,
    "Storm caster melee hit opens Clash awaiting Stitch confirm");
var confirmed = StormGuardRules.Advance(clashed!.Value, StormGuardSignal.Confirm, 1, 6u, Vector2.Zero);
Check(confirmed.HasValue && StormGuardRules.ShieldResult(confirmed.Value) == true,
    "Cross Stitch Confirm validates Storm Guard shield");
var caught = StormGuardRules.Advance(confirmed!.Value, StormGuardSignal.Catch, 1, 6u, new Vector2(6f, 0f));
Check(caught.HasValue && caught.Value.GuardBeat == StormGuardRules.Catch && StormGuardRules.Follows(confirmed.Value, caught.Value),
    "Storm Guard advances monotonically to Catch");
Check(StormGuardRules.NextDamage(StormGuardRules.Catch, 0.10f) == 0 &&
      StormGuardRules.NextDamage(StormGuardRules.Catch, 0.15f) == 4 &&
      StormGuardRules.NextDamage(StormGuardRules.Catch + 1, 0.20f) == 4 &&
      StormGuardRules.NextDamage(StormGuardRules.Catch + 2, 0.25f) == 10,
    "Storm Guard follow-up deals 4 / 4 / 10 at 0.15s / 0.20s / 0.25s");

// 22. Phase 3 #5: Rune Surge (万象归墟) — Overlaps, Select max 6 runes sorted by angle, CanRecall, Damage, RuneWaveTracker.
comboEngine.Clear();
comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Storm, 7u, 0f, new Vector2(0f, 0f), true), 50.0f);
comboEngine.Accept(1, "Tut_01", new ComboInputData(ComboAction.Silk, 7u, 0f, new Vector2(3f, 0f), false, ComboSkillFlavor.Rage), 50.2f);
var runePair = comboEngine.Match(50.2f, true, (_, _) => ComboLink.Free);
Check(runePair.HasValue && runePair.Value.Form == ComboForm.RuneSurge,
    "Rune Rage overlapping Thread Storm forms Rune Surge");
var rawRunes = Enumerable.Range(0, 8).Select(i => new RunePointData(new Vector2(MathF.Cos(i) * 4f, MathF.Sin(i) * 4f), 0.1f + i * 0.05f)).ToArray();
var pickedRunes = RuneSurgeRules.Select(rawRunes, Vector2.Zero);
Check(pickedRunes.Length == RuneSurgeRules.MaxRunes && RuneSurgeRules.Damage(pickedRunes.Length) == 24,
    "Rune Surge selects max 6 runes and deals 12 + 2*6 = 24 dmg");
Check(!RuneSurgeRules.CanRecall(rawRunes, 0.6f) && RuneSurgeRules.CanRecall(rawRunes, 0.85f),
    "Rune Surge recalls once max(first+0.7s, last+0.1s) elapses");
var waveTracker = new RuneWaveTracker();
Check(!waveTracker.Advance(RuneSurgeRules.Vent - 1, 1f) && waveTracker.Advance(RuneSurgeRules.Vent, 2f) &&
      waveTracker.TryEnter(500) && !waveTracker.TryEnter(500),
    "RuneWaveTracker activates at Vent frame and hits each enemy once");

// 23. Phase 3 #6: Double Stitch (双面绣) — Flanks, PairNail up to 3 nails, 4 / 4 / 6 damage.
comboEngine.Clear();
comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Storm, 8u, 0f, new Vector2(6f, 0f), true), 60.0f);
comboEngine.Accept(1, "Tut_01", new ComboInputData(ComboAction.Silk, 8u, 0f, new Vector2(0f, 0f), true, ComboSkillFlavor.Nails), 60.1f);
var nailHit1 = new NailContactData(8u, 1, new Vector2(4f, 0f), new Vector2(1f, 0f), "Enemies/Boss");
var stitchPair1 = comboEngine.PairNail(1, "Tut_01", nailHit1, 60.2f, new Vector2(4.5f, 0f), (_, _) => ComboLink.Free, _ => new Vector2(6f, 0f));
Check(stitchPair1.HasValue && stitchPair1.Value.Form == ComboForm.DoubleStitch,
    "Flanking Pale Nail facing Thread Storm triggers Double Stitch");
var stitchDup = comboEngine.PairNail(1, "Tut_01", nailHit1, 60.22f, new Vector2(4.5f, 0f), (_, _) => ComboLink.Free, _ => new Vector2(6f, 0f));
Check(!stitchDup.HasValue, "Duplicate nail index rejected");
var nailHit3 = new NailContactData(8u, 3, new Vector2(4f, 0f), new Vector2(1f, 0f), "Enemies/Boss");
var stitchPair3 = comboEngine.PairNail(1, "Tut_01", nailHit3, 60.25f, new Vector2(4.5f, 0f), (_, _) => ComboLink.Free, _ => new Vector2(6f, 0f));
Check(stitchPair3.HasValue && DoubleStitchRules.Damage(1) == 4 && DoubleStitchRules.Damage(2) == 4 && DoubleStitchRules.Damage(3) == 6,
    "Up to 3 Pale Nails pair with same storm for 4 / 4 / 6 damage");

// 24. Phase 3 #7 & #8: Silk Web (天罗地网) + Linked Web + WebContactCooldown + Sever (断弦斩) & 4.0s cooldown.
comboEngine.Clear();
comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Silk, 9u, 0f, Vector2.Zero, true, linkToken: 555u), 70.0f, linkedPartnerId: 1, linkedToken: 555u);
var linkedWeb = comboEngine.TakeLinkedWeb(_ => (1, 555u));
Check(linkedWeb.HasValue && linkedWeb.Value.LinkedWeb && linkedWeb.Value.FirstPeer == 0 && linkedWeb.Value.SecondPeer == 1,
    "Single Silk skill while Cross-Silk linked creates Linked Web immediately");
var twinSuperseder = new ComboShowData(99u, 1u, ComboForm.Storm, ComboPhase.Live, 0, 0, 1, 9u, 10u, Vector2.Zero, Vector2.One, default, default, 6f, 2f);
Check(twinSuperseder.SupersedesWeb(linkedWeb!.Value), "Higher combo supersedes active Linked Web");
var webCd = new WebContactCooldown();
Check(webCd.Enter(300, 1.0f) && !webCd.Enter(300, 1.35f) && webCd.Enter(300, 1.41f),
    "Silk Web enforces 0.4s per-enemy contact interval");

// Sever: linked opposing outward dashes with 4.0s cooldown.
comboEngine.Clear();
comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Dash, 10u, 0f, new Vector2(0f, 0f), facingRight: false), 80.0f);
comboEngine.Accept(1, "Tut_01", new ComboInputData(ComboAction.Dash, 10u, 0f, new Vector2(3f, 0f), facingRight: true), 80.1f);
var severPair = comboEngine.Match(80.1f, true, (_, _) => ComboLink.Linked);
Check(severPair.HasValue && severPair.Value.Form == ComboForm.Sever,
    "Cross-Silk linked outward opposing dashes form Sever");
comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Dash, 11u, 0f, new Vector2(0f, 0f), facingRight: false), 82.0f);
comboEngine.Accept(1, "Tut_01", new ComboInputData(ComboAction.Dash, 11u, 0f, new Vector2(3f, 0f), facingRight: true), 82.1f);
Check(!comboEngine.Match(82.1f, true, (_, _) => ComboLink.Linked).HasValue,
    "Sever respects 4.0s pair cooldown");
comboEngine.Accept(0, "Tut_01", new ComboInputData(ComboAction.Dash, 12u, 0f, new Vector2(0f, 0f), facingRight: false), 84.2f);
comboEngine.Accept(1, "Tut_01", new ComboInputData(ComboAction.Dash, 12u, 0f, new Vector2(3f, 0f), facingRight: true), 84.3f);
Check(comboEngine.Match(84.3f, true, (_, _) => ComboLink.Linked) is { Form: ComboForm.Sever },
    "Sever re-arms after 4.0s cooldown");

// 25. Phase 4: Eager HostStateSnapshot handshake race & 3-client mixed/reconnect capability ledger.
var raceGuest = new CoopClientCapabilityState(localProtocolVersion: 4);
raceGuest.OnConnected(10.0);
// Host pushes eager snapshot([0]) before Guest 1 has sent its first ClientHello.
raceGuest.OnHostSnapshot(new CoopHostSnapshotMessage(4, allRules, new ushort[] { 0 }), localPlayerId: 1);
Check(raceGuest.State == CoopSessionCapabilityState.Active && !raceGuest.IsLocalAcknowledged,
    "Eager host snapshot without local peer leaves IsLocalAcknowledged=false");
Check(raceGuest.TickShouldSendHello(10.0), "Unacknowledged Active client MUST still send ClientHello immediately");
Check(!raceGuest.TickShouldSendHello(10.5) && raceGuest.TickShouldSendHello(11.1),
    "Unacknowledged Active client retries ClientHello every 1s until acknowledged");
raceGuest.OnHostSnapshot(new CoopHostSnapshotMessage(4, allRules, new ushort[] { 0, 1 }), localPlayerId: 1);
Check(raceGuest.IsLocalAcknowledged && !raceGuest.TickShouldSendHello(12.5),
    "Once host snapshot acknowledges local peerId, ClientHello retries stop");

// 3-client mixed room (Host 0 + Extension Guest 1 + Vanilla Guest 2) + disconnect & reconnect.
var mixedLedger = new CoopHostCapabilityLedger(protocolVersion: 4);
mixedLedger.StartSession(allRules);
Check(mixedLedger.RecordClientHello(0, 4, out _) && mixedLedger.RecordClientHello(1, 4, out _),
    "3-client mixed ledger accepts Host 0 and Extension Guest 1");
// Vanilla Guest 2 never sends ClientHello.
var snapMixed = mixedLedger.BuildSnapshot();
var guest1Cap = new CoopClientCapabilityState(localProtocolVersion: 4);
guest1Cap.OnConnected(20.0);
guest1Cap.OnHostSnapshot(snapMixed, localPlayerId: 1);
Check(guest1Cap.IsInteractionActiveWith(1, 0) && !guest1Cap.IsInteractionActiveWith(1, 2),
    "Mixed room enables 1<->0 interaction while isolating vanilla Guest 2");
Check(mixedLedger.RemovePeer(1) && mixedLedger.ReadyPeerCount == 1 && !mixedLedger.IsPeerReady(1),
    "Disconnecting Extension Guest 1 drops readyPeers to 1 cleanly");
Check(mixedLedger.RecordClientHello(1, 4, out _) && mixedLedger.ReadyPeerCount == 2 && mixedLedger.IsPeerReady(1),
    "Reconnecting Extension Guest 1 restores readyPeers=2 cleanly");
Check(CoopActionsMetadata.MinimumSilkConnectVersion == "0.2.5" &&
      CoopActionsMetadata.TestedGameVersion == "1.1.33502" &&
      CoopActionsMetadata.TestedSteamBuild == "27590378",
    "Version metadata reflects SilkConnect 0.2.5+ and Silksong 1.1.33502 / 27590378");

// 26. Live host rule updates & client snapshot bitmask sync.
var liveLedger = new CoopHostCapabilityLedger(protocolVersion: 4);
liveLedger.StartSession(allRules);
Check(liveLedger.RecordClientHello(0, 4, out _) && liveLedger.RecordClientHello(1, 4, out _),
    "Live rules ledger registers Host 0 and Guest 1");
Check(!liveLedger.UpdateRules(allRules), "No-op UpdateRules returns false");
var noDuet = allRules.WithFlag(CoopActionRuleFlags.CoopDuet, false);
Check(liveLedger.UpdateRules(noDuet) && liveLedger.ActiveRules == noDuet,
    "UpdateRules updates ActiveRules when bitmask changes");
var liveClient = new CoopClientCapabilityState(localProtocolVersion: 4);
liveClient.OnConnected(30.0);
liveClient.OnHostSnapshot(liveLedger.BuildSnapshot(), localPlayerId: 1);
Check(liveClient.State == CoopSessionCapabilityState.Active &&
      !liveClient.EffectiveRules.CoopDuet &&
      liveClient.EffectiveRules.CoopClash &&
      liveClient.IsInteractionActiveWith(1, 0),
    "Client syncs disabled single rule bit while staying Active");
var masterOffLive = noDuet.WithFlag(CoopActionRuleFlags.MasterEnabled, false);
Check(liveLedger.UpdateRules(masterOffLive), "Host can disable MasterEnabled live");
liveClient.OnHostSnapshot(liveLedger.BuildSnapshot(), localPlayerId: 1);
Check(!liveClient.EffectiveRules.MasterEnabled && !liveClient.IsInteractionActiveWith(1, 0),
    "Disabling MasterEnabled live deactivates peer interaction on client");
Check(liveClient.FormatStatusBanner(isHost: false).Contains("关闭合作玩法总开关", StringComparison.Ordinal),
    "Disabled master status banner explains master switch is off");
Check(liveLedger.UpdateRules(allRules), "Host restores all rules live");
liveClient.OnHostSnapshot(liveLedger.BuildSnapshot(), localPlayerId: 1);
Check(liveClient.EffectiveRules == allRules && liveClient.IsInteractionActiveWith(1, 0),
    "Restoring all rules live re-enables peer interaction cleanly");

// 27. Out-of-order HostStateSnapshot revision guard & deferred localPlayerId acknowledgement.
var revLedger = new CoopHostCapabilityLedger(protocolVersion: 4);
revLedger.StartSession(allRules);
revLedger.RecordClientHello(0, 4, out _);
var snapRevOld = revLedger.BuildSnapshot(); // rev=2, peers=[0]
revLedger.RecordClientHello(1, 4, out _);
var snapRevNew = revLedger.BuildSnapshot(); // rev=3, peers=[0,1]
Check(snapRevNew.Revision > snapRevOld.Revision, "Snapshot revision increments monotonically on peer changes");
var encodedRev = CoopWireCodec.EncodeHostSnapshot(snapRevNew);
Check(CoopWireCodec.TryDecodeHostSnapshot(encodedRev, out var decodedRev) && decodedRev.Revision == snapRevNew.Revision,
    "HostStateSnapshot wire codec round-trips Revision");
var oooClient = new CoopClientCapabilityState(localProtocolVersion: 4);
oooClient.OnConnected(40.0);
// Newer rev=3 arrives BEFORE localPlayerId is known, then stale rev=2 arrives out of order:
Check(oooClient.OnHostSnapshot(snapRevNew, localPlayerId: null), "Newer snapshot accepted even before localPlayerId known");
Check(oooClient.ReadyPeerCount == 2 && !oooClient.IsLocalAcknowledged,
    "Deferred localPlayerId keeps IsLocalAcknowledged=false until evaluated");
oooClient.ReevaluateLocalAcknowledgement(1);
Check(oooClient.IsLocalAcknowledged, "ReevaluateLocalAcknowledgement flips ack=True once localPlayerId=1 resolves");
Check(!oooClient.OnHostSnapshot(snapRevOld, localPlayerId: 1),
    "Stale out-of-order rev=2 snapshot is rejected after rev=3");
Check(oooClient.ReadyPeerCount == 2 && oooClient.IsLocalAcknowledged,
    "Stale snapshot cannot regress ReadyPeerCount from 2 back to 1");

Console.WriteLine($"CoopActionsRules: {passed} checks passed.");
