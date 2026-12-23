using System.Text.Json;
using Common;
using Domain.Cards;
using Domain.Entities;
using DTO.Cards;
using Interface.Persistence;
using Interface.UseCases;
using UseCases.Scoring;
using static UseCases.Cards.CardPlayMessages;

namespace UseCases.Cards;

/// <summary>
/// SPEC-032, entrega 2 (§6): uso de las cartas. El orden de comprobación y los textos están en
/// <see cref="CardPlayMessages"/>. Un uso rechazado no gasta la copia ni escribe nada.
/// </summary>
public class CardPlayApplication : ICardPlayApplication
{
    private const string Empate = "EMPATE";
    private const string PhaseBefore = "BEFORE";
    private const string PhaseDuring = "DURING";
    private const string PhaseClosed = "CLOSED";
    private const string ComodinKey = "comodin";
    private const string StatusPre = "pre";
    private const string StatusInProgress = "in";
    private const string StatusFinished = "post";
    private const int LateWindowMinutes = CardEffectRules.LateWindowMinutes;
    private const int MinGap = CardEffectRules.DefaultMinGap;
    private static readonly StringComparison Ci = StringComparison.OrdinalIgnoreCase;
    private static readonly TimeZoneInfo MexicoZone = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "Central Standard Time (Mexico)" : "America/Mexico_City");

    private readonly IUnitOfWork _unitOfWork;
    private readonly ScoringEngine _scoring;
    private readonly CardInfoService _info;
    private readonly TimeProvider _timeProvider;

    public CardPlayApplication(
        IUnitOfWork unitOfWork,
        ScoringEngine scoring,
        CardInfoService info,
        TimeProvider? timeProvider = null)
    {
        _unitOfWork = unitOfWork;
        _scoring = scoring;
        _info = info;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<Response<CardPlayStateDto>> GetStateAsync(int quinielaId, int? weekId, int userId, CancellationToken ct = default)
    {
        var (play, error) = await LoadAsync(quinielaId, weekId, userId, ct);
        if (play == null) return Fail<CardPlayStateDto>(error!);

        var general = GeneralFailure(play);
        var mine = play.WeekUses.FirstOrDefault(u => u.MemberId == play.Membership.Id);

        var dto = new CardPlayStateDto
        {
            WeekId = play.Week.Id,
            WeekName = play.Week.DisplayName,
            Phase = play.Phase,
            Gap = play.Gap,
            MinGap = MinGap,
            LeaderAlias = play.LeaderAlias,
            CanPlay = general == null,
            Reason = general,
            MyUse = mine == null ? null : BuildUseDto(
                mine, mine.MemberCard?.CardNumber ?? 0, play.Membership.Alias, play.Membership.User?.AvatarUrl,
                ParseSelections(mine), play.Matches, play.WeekPicks, ParseInfo(mine), CanChooseReserved(mine, play.Matches, play.Now)),
            Matches = play.Matches.Select(m => new CardPlayMatchDto
            {
                MatchId = m.Id,
                HomeAbbr = m.HomeTeam.Abbreviation,
                HomeName = m.HomeTeam.Name,
                AwayAbbr = m.AwayTeam.Abbreviation,
                AwayName = m.AwayTeam.Name,
                DateUtc = m.DateUtc,
                MyPick = play.MyPickFor(m.Id)?.PickAbbr,
                IsOpen = IsOpenMatch(m, play.Now),
                IsSunday = play.SundayMatchIds.Contains(m.Id)
            }).ToList(),
            Effects = BuildEffects(play),
            OtherUses = play.WeekUses
                .Where(u => u.MemberId != play.Membership.Id && IsVisible(u, play))
                .OrderBy(u => u.UsedAtUtc)
                .Select(u => BuildUseDto(
                    u, u.MemberCard?.CardNumber ?? 0, u.Member?.Alias ?? string.Empty, u.Member?.User?.AvatarUrl,
                    ParseSelections(u).Where(s => play.Matches.Any(m => m.Id == s.MatchId && HasStarted(m, play.Now))).ToList(),
                    play.Matches, play.WeekPicks, Array.Empty<string>(), canChoose: false))
                .ToList()
        };

        return Ok(dto);
    }

    public async Task<Response<CardUseDto>> UseAsync(int quinielaId, int userId, UseCardRequestDto request, CancellationToken ct = default)
    {
        var (play, error) = await LoadAsync(quinielaId, request.WeekId, userId, ct);
        if (play == null) return Fail<CardUseDto>(error!);

        // Orden de §6.1: 4, 6, 7, 8 y luego las reglas del efecto (9 a 17) y las de los partidos (18 a 23).
        if (!play.IsOpen) return Fail<CardUseDto>(Archived);
        if (play.Phase == PhaseClosed) return Fail<CardUseDto>(WeekClosed);

        if (!CardCatalog.Exists(request.CardNumber)) return Fail<CardUseDto>(NoCard);
        var copies = play.Copies.Where(c => c.CardNumber == request.CardNumber).ToList();
        if (copies.Count == 0) return Fail<CardUseDto>(NoCard);
        var copy = copies
            .Where(c => !play.UsedCopyIds.Contains(c.Id))
            .OrderBy(c => c.Id)
            .FirstOrDefault();
        if (copy == null) return Fail<CardUseDto>(NoFreeCopies);

        var rule = CardEffectRules.Get(CardCatalog.Get(request.CardNumber).EffectKey);
        var ruleFailure = RuleFailure(play, rule);
        if (ruleFailure != null) return Fail<CardUseDto>(ruleFailure);

        var items = request.Items ?? new List<UseCardItemDto>();
        if (items.Count < rule.MinMatches || items.Count > rule.MaxMatches)
            return Fail<CardUseDto>(MatchCount(rule.MinMatches, rule.MaxMatches));

        var ids = items.Select(i => i.MatchId).ToList();
        if (ids.Distinct().Count() != ids.Count) return Fail<CardUseDto>(InvalidMatches);

        var targets = new List<Match>();
        foreach (var id in ids)
        {
            var match = play.Matches.FirstOrDefault(m => m.Id == id);
            if (match == null) return Fail<CardUseDto>(InvalidMatches);
            targets.Add(match);
        }
        if (targets.Any(m => !IsOpenMatch(m, play.Now))) return Fail<CardUseDto>(MatchStarted);

        var chosen = new string?[targets.Count];
        if (rule.PickMode != CardPickMode.None)
        {
            for (var i = 0; i < targets.Count; i++)
            {
                chosen[i] = Canonical(items[i].PickAbbr, targets[i], allowTie: rule.PickMode == CardPickMode.Outcome);
                if (chosen[i] == null) return Fail<CardUseDto>(InvalidPick);
            }
        }

        var (plan, planError) = BuildPlan(play, rule, targets, chosen);
        if (planError != null || plan == null) return Fail<CardUseDto>(planError ?? InvalidPick);

        var infoLines = CardInfoService.IsInfoEffect(rule.Key)
            ? await _info.BuildAsync(rule.Key, targets, new CardInfoContext(play.Membership.Id, play.LeaderMemberId, play.LeaderAlias, play.WeekPicks), ct)
            : Array.Empty<string>();

        var use = new CardUse
        {
            QuinielaId = quinielaId,
            MemberId = play.Membership.Id,
            WeekId = play.Week.Id,
            MemberCardId = copy.Id,
            EffectKey = rule.Key,
            MatchId = targets.FirstOrDefault()?.Id,
            SelectionJson = CardSelection.Serialize(plan.Selections),
            InfoJson = infoLines.Count > 0 ? JsonSerializer.Serialize(infoLines) : null,
            GapAtUse = play.Gap ?? 0,
            UsedAtUtc = play.Now,
            Active = true
        };

        var logs = plan.AuditPicks.Select(a => new PickAuditLog
        {
            QuinielaId = quinielaId,
            WeekId = play.Week.Id,
            MemberId = play.Membership.Id,
            MatchId = a.MatchId,
            PickAbbr = a.PickAbbr,
            Source = "CARD",
            Action = "card-" + rule.Key,
            Active = true,
            Timestamp = play.Now
        }).ToList();

        if (!await _unitOfWork.CardUses.TryAddAsync(use, logs, ct)) return Fail<CardUseDto>(AlreadyUsedInWeek);

        var dto = BuildUseDto(
            use, copy.CardNumber, play.Membership.Alias, play.Membership.User?.AvatarUrl,
            plan.Selections, targets, play.WeekPicks, infoLines, canChoose: rule.Key == ComodinKey);
        return Ok(dto, CardUsed);
    }

    public async Task<Response<CardUseDto>> ChooseReservedPickAsync(int quinielaId, int userId, int useId, string pickAbbr, CancellationToken ct = default)
    {
        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null) return Fail<CardUseDto>(QuinielaNotFound);

        var membership = await _unitOfWork.QuinielaMembers.GetMembershipAsync(quinielaId, userId);
        if (membership == null || !membership.Active) return Fail<CardUseDto>(NotMember);

        var league = quiniela.LeagueId is int leagueId ? await _unitOfWork.Leagues.GetAsync(leagueId) : null;
        if (!quiniela.CardsEnabled || !CardApplication.IsEligible(quiniela, league)) return Fail<CardUseDto>(CardsOff);
        if (!CardApplication.IsOpen(quiniela)) return Fail<CardUseDto>(Archived);

        var uses = ListOf(await _unitOfWork.CardUses.GetMemberUsesAsync(quinielaId, membership.Id, ct));
        var use = uses.FirstOrDefault(u => u.Id == useId && u.EffectKey == ComodinKey);
        if (use == null || use.MatchId is not int matchId) return Fail<CardUseDto>(NoCardHere);

        var match = await _unitOfWork.Matches.GetByIdWithTeamsAsync(matchId);
        if (match == null) return Fail<CardUseDto>(NoCardHere);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (!IsOpenMatch(match, now)) return Fail<CardUseDto>(MatchStarted);

        var canonical = Canonical(pickAbbr, match, allowTie: true);
        if (canonical == null) return Fail<CardUseDto>(InvalidPick);

        var selections = ParseSelections(use)
            .Select(s => s.MatchId == matchId ? s with { PickAbbr = canonical } : s)
            .ToList();

        var log = new PickAuditLog
        {
            QuinielaId = quinielaId,
            WeekId = use.WeekId,
            MemberId = membership.Id,
            MatchId = matchId,
            PickAbbr = canonical,
            Source = "CARD",
            Action = "card-" + ComodinKey,
            Active = true,
            Timestamp = now
        };
        await _unitOfWork.CardUses.UpdateSelectionAsync(use.Id, CardSelection.Serialize(selections), log, ct);

        var weekPicks = ListOf(await _unitOfWork.Picks.GetAllPicksForWeekAsync(quinielaId, use.WeekId));
        var dto = BuildUseDto(
            use, use.MemberCard?.CardNumber ?? 0, membership.Alias, membership.User?.AvatarUrl,
            selections, new[] { match }, weekPicks, ParseInfo(use), canChoose: true);
        return Ok(dto, PickSaved);
    }

    // ---------------- Carga de datos y jornada ----------------

    /// <summary>Estado de la quiniela, la jornada y el usuario. Los motivos de rechazo son los de §6.1, casos 1 a 3 y 5.</summary>
    private async Task<(Play? Play, string? Error)> LoadAsync(int quinielaId, int? weekId, int userId, CancellationToken ct)
    {
        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        if (quiniela == null) return (null, QuinielaNotFound);

        var membership = await _unitOfWork.QuinielaMembers.GetMembershipAsync(quinielaId, userId);
        if (membership == null || !membership.Active) return (null, NotMember);

        var league = quiniela.LeagueId is int leagueId ? await _unitOfWork.Leagues.GetAsync(leagueId) : null;
        if (!quiniela.CardsEnabled || !CardApplication.IsEligible(quiniela, league)) return (null, CardsOff);

        var lg = league!;
        var seasonId = quiniela.SeasonId!.Value;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var weeks = ListOf(await _unitOfWork.Weeks.GetBySeasonIdAsync(seasonId))
            .Where(w => w.Active && w.SeasonId == seasonId && w.WeekNumber <= lg.WeeksCount && !lg.IsPlayoffWeek(w.WeekNumber))
            .OrderBy(w => w.WeekNumber)
            .ToList();

        var week = weekId is int id
            ? weeks.FirstOrDefault(w => w.Id == id)
            : await CurrentWeekAsync(weeks, now);
        if (week == null) return (null, WeekNotInQuiniela);

        var matches = ListOf(await _unitOfWork.Matches.GetByWeekIdAsync(week.Id))
            .Where(m => m.Active)
            .OrderBy(m => m.DateUtc)
            .ToList();
        var weekPicks = ListOf(await _unitOfWork.Picks.GetAllPicksForWeekAsync(quinielaId, week.Id));
        var quinielaPicks = ListOf(await _unitOfWork.Picks.GetAllPicksForQuinielaAsync(quinielaId));

        var cardUses = _unitOfWork.CardUses;
        var memberUses = cardUses == null ? new List<CardUse>() : ListOf(await cardUses.GetMemberUsesAsync(quinielaId, membership.Id, ct));
        var weekUses = cardUses == null ? new List<CardUse>() : ListOf(await cardUses.GetWeekUsesAsync(quinielaId, week.Id, ct));
        var copies = ListOf(await _unitOfWork.Cards.GetQuinielaCardsAsync(quinielaId, ct))
            .Where(c => c.MemberId == membership.Id)
            .ToList();

        var (gap, leaderAlias, leaderId) = await DistanceAsync(quinielaId, seasonId, week.WeekNumber, membership.Id, quinielaPicks, ct);

        var cierre = week.FirstGameUtc ?? (matches.Count > 0 ? matches.Min(m => m.DateUtc) : (DateTime?)null);
        var anyStarted = matches.Any(m => m.StatusState is StatusInProgress or StatusFinished);
        // Una jornada sin partidos activos no admite cartas: se trata como cerrada (caso 6).
        var phase = matches.Count == 0 ? PhaseClosed : (week.Status switch
        {
            "PUBLISHED" when !anyStarted && (cierre == null || now < cierre) => PhaseBefore,
            "SCORED" or "DRAFT" => PhaseClosed,
            _ => PhaseDuring
        });

        var play = new Play
        {
            Quiniela = quiniela,
            Membership = membership,
            Week = week,
            Matches = matches,
            WeekPicks = weekPicks,
            QuinielaPicks = quinielaPicks,
            MemberUses = memberUses,
            WeekUses = weekUses,
            Copies = copies,
            UsedCopyIds = memberUses.Select(u => u.MemberCardId).ToHashSet(),
            Now = now,
            Phase = phase,
            Cierre = cierre,
            Gap = gap,
            LeaderAlias = leaderAlias,
            LeaderMemberId = leaderId,
            SundayMatchIds = SundayMatchIds(matches)
        };
        return (play, null);
    }

    /// <summary>Jornada vigente: la de menor número con partido abierto entre las publicadas o bloqueadas; si no, la de menor número; si no, la calificada de mayor número.</summary>
    private async Task<Week?> CurrentWeekAsync(IReadOnlyList<Week> weeks, DateTime now)
    {
        var candidates = weeks.Where(w => w.Status is "PUBLISHED" or "LOCKED").ToList();
        foreach (var candidate in candidates)
        {
            var matches = ListOf(await _unitOfWork.Matches.GetByWeekIdAsync(candidate.Id));
            if (matches.Any(m => m.Active && IsOpenMatch(m, now))) return candidate;
        }

        return candidates.FirstOrDefault()
               ?? weeks.Where(w => w.Status == "SCORED").OrderByDescending(w => w.WeekNumber).FirstOrDefault();
    }

    /// <summary>
    /// Distancia con el líder: primero de la general de jornadas anteriores menos sus puntos. Null si no hay picks calificados de esas jornadas.
    /// </summary>
    private async Task<(int? Gap, string? LeaderAlias, int? LeaderId)> DistanceAsync(
        int quinielaId, int seasonId, int weekNumber, int memberId, IReadOnlyList<Pick> quinielaPicks, CancellationToken ct)
    {
        var hasBaseline = quinielaPicks.Any(p =>
            p.IsHit.HasValue && p.Match?.Week is { } w && w.SeasonId == seasonId && w.WeekNumber < weekNumber);
        if (!hasBaseline) return (null, null, null);

        var members = ListOf(await _unitOfWork.QuinielaMembers.GetMembersAsync(quinielaId))
            .Where(m => m.Active)
            .ToList();
        var awards = ListOf(await _unitOfWork.WeeklyAwards.GetAllAwardsForQuinielaAsync(quinielaId));
        var cardPoints = _unitOfWork.CardUses == null
            ? null
            : await _unitOfWork.CardUses.GetSeasonPointsAsync(quinielaId, seasonId, ct);

        var standings = _scoring.CalculateGeneralStandings(
            members, quinielaPicks, seasonId, weekNumber - 1, awards, false, cardPoints);

        var leader = standings.OrderBy(s => s.Rank).FirstOrDefault();
        if (leader == null) return (null, null, null);

        var mine = standings.FirstOrDefault(s => s.MemberId == memberId)?.Points ?? 0;
        return (leader.Points - mine, leader.Alias, leader.MemberId);
    }

    // ---------------- Reglas ----------------

    /// <summary>Casos 10, 12, 13 y 17 con la jornada abierta (CanPlay). Orden: 4, 6, 10, 12, 13 (con 6 puntos) y 17.</summary>
    private static string? GeneralFailure(Play p)
    {
        if (!p.IsOpen) return Archived;
        if (p.Phase == PhaseClosed) return WeekClosed;
        if (p.UsedCardThisWeek) return AlreadyUsedInWeek;
        if (p.Gap is not int gap) return NoBaseline;
        if (gap < MinGap) return GapTooSmall(MinGap, gap);
        if (p.Phase == PhaseDuring && !p.HasManualPick) return AutoFilledWeek;
        return null;
    }

    /// <summary>Casos 4 y 6 y, después, las reglas del efecto: 9 a 17.</summary>
    private static string? EffectFailure(Play p, CardEffectRule rule)
    {
        if (!p.IsOpen) return Archived;
        if (p.Phase == PhaseClosed) return WeekClosed;
        return RuleFailure(p, rule);
    }

    /// <summary>Casos 9 a 17 de §6.1 para un efecto, en su orden.</summary>
    private static string? RuleFailure(Play p, CardEffectRule rule)
    {
        if (rule.Window == CardPlayWindow.Unavailable) return Unavailable;
        if (p.UsedCardThisWeek) return AlreadyUsedInWeek;
        if (p.UsesOf(rule.Key) >= rule.MaxUses) return EffectCap;
        if (p.Gap is not int gap) return NoBaseline;
        if (gap < rule.MinGap) return GapTooSmall(rule.MinGap, gap);

        var window = WindowFailure(p, rule);
        if (window != null) return window;

        if (p.Phase == PhaseDuring && !p.HasManualPick) return AutoFilledWeek;
        return null;
    }

    private static string? WindowFailure(Play p, CardEffectRule rule)
    {
        switch (rule.Window)
        {
            case CardPlayWindow.BeforeLock:
                return p.Phase == PhaseBefore ? null : OnlyBeforeLock;
            case CardPlayWindow.AfterLock:
                return p.Phase == PhaseDuring ? null : OnlyAfterLock;
            case CardPlayWindow.FirstHalfHour:
                if (p.Phase == PhaseBefore) return OnlyAfterLock;
                var cierre = p.Cierre ?? p.Now;
                return p.Now >= cierre.AddMinutes(LateWindowMinutes) ? OnlyFirstHalfHour : null;
            default:
                return null;
        }
    }

    // ---------------- Reglas propias de cada efecto (§6.2) ----------------

    private static (EffectPlan? Plan, string? Error) BuildPlan(Play p, CardEffectRule rule, IReadOnlyList<Match> targets, string?[] chosen)
    {
        switch (rule.Key)
        {
            case "var":
            case "refuerzo":
            case "ultimo":
                return BuildChange(p, rule, targets, chosen);
            case "enroque":
                return BuildSwap(p, targets);
            case "dobleop":
                return BuildExtraPick(p, targets[0], chosen[0]!);
            case "gafete":
                return BuildRepeat(p, targets[0]);
            case "espia":
                return BuildSpy(p, targets[0]);
            default:
                return (new EffectPlan(Selections(targets, chosen), Array.Empty<AuditPick>()), null);
        }
    }

    /// <summary>«var», «refuerzo» y «ultimo»: cambian el pick guardado por otro resultado.</summary>
    private static (EffectPlan? Plan, string? Error) BuildChange(Play p, CardEffectRule rule, IReadOnlyList<Match> targets, string?[] chosen)
    {
        var saved = new List<string>();
        foreach (var match in targets)
        {
            var pick = p.MyPickFor(match.Id);
            if (pick == null) return (null, PicksNotSaved);
            saved.Add(pick.PickAbbr);
        }

        for (var i = 0; i < targets.Count; i++)
        {
            if (string.Equals(chosen[i], saved[i].Trim(), Ci)) return (null, ChooseDifferent);
        }

        if (rule.Key == "refuerzo" && targets.Any(m => !p.SundayMatchIds.Contains(m.Id)))
            return (null, SundayOnly);

        var audit = targets.Select((m, i) => new AuditPick(m.Id, chosen[i]!)).ToList();
        return (new EffectPlan(Selections(targets, chosen), audit), null);
    }

    /// <summary>«enroque»: al partido A se le da la posición de B y al revés (local, empate o visitante).</summary>
    private static (EffectPlan? Plan, string? Error) BuildSwap(Play p, IReadOnlyList<Match> targets)
    {
        var a = targets[0];
        var b = targets[1];
        var pickA = p.MyPickFor(a.Id);
        var pickB = p.MyPickFor(b.Id);
        if (pickA == null || pickB == null) return (null, PicksNotSaved);
        if (Canonical(pickA.PickAbbr, a, allowTie: true) == null || Canonical(pickB.PickAbbr, b, allowTie: true) == null)
            return (null, InvalidPick);

        var positionA = PositionOf(pickA.PickAbbr, a);
        var positionB = PositionOf(pickB.PickAbbr, b);
        if (positionA == positionB) return (null, SameTypeSwap);

        var newA = OutcomeAt(positionB, a);
        var newB = OutcomeAt(positionA, b);
        var selections = new List<CardSelection> { new(a.Id, newA), new(b.Id, newB) };
        var audit = new List<AuditPick> { new(a.Id, newA), new(b.Id, newB) };
        return (new EffectPlan(selections, audit), null);
    }

    /// <summary>«dobleop»: un resultado extra distinto al guardado.</summary>
    private static (EffectPlan? Plan, string? Error) BuildExtraPick(Play p, Match match, string extra)
    {
        var saved = p.MyPickFor(match.Id);
        if (saved == null) return (null, SaveFirst);
        if (string.Equals(extra, saved.PickAbbr.Trim(), Ci)) return (null, ChooseDifferent);

        return (new EffectPlan(new List<CardSelection> { new(match.Id, extra) }, Array.Empty<AuditPick>()), null);
    }

    /// <summary>«gafete» (Cábala): el pick guardado debe repetir el mejor resultado de un equipo del partido.</summary>
    private static (EffectPlan? Plan, string? Error) BuildRepeat(Play p, Match match)
    {
        var saved = p.MyPickFor(match.Id);
        if (saved == null) return (null, SaveFirst);
        if (!RepeatsBestResult(p, match, saved.PickAbbr)) return (null, NotBestRepeat);

        var pick = Canonical(saved.PickAbbr, match, allowTie: true) ?? saved.PickAbbr;
        return (new EffectPlan(new List<CardSelection> { new(match.Id, pick) }, Array.Empty<AuditPick>()), null);
    }

    /// <summary>«espia»: el líder de la general debe tener pick guardado en el partido.</summary>
    private static (EffectPlan? Plan, string? Error) BuildSpy(Play p, Match match)
    {
        if (p.LeaderMemberId is not int leaderId
            || !p.WeekPicks.Any(x => x.MemberId == leaderId && x.MatchId == match.Id))
            return (null, LeaderNoPick);

        return (new EffectPlan(new List<CardSelection> { new(match.Id, null) }, Array.Empty<AuditPick>()), null);
    }

    /// <summary>
    /// Por cada equipo del partido se cuentan, en jornadas anteriores de la temporada, los picks acertados del miembro
    /// donde jugó ese equipo: gana, empata o pierde. Los tipos con el máximo (al menos 1) son su mejor resultado.
    /// Vale si el tipo del pick actual coincide con el mejor de cualquiera de los dos equipos.
    /// </summary>
    private static bool RepeatsBestResult(Play p, Match match, string pick)
    {
        var past = p.QuinielaPicks
            .Where(x => x.MemberId == p.Membership.Id
                        && x.IsHit == true
                        && x.Match?.Week is { } w
                        && w.SeasonId == p.Week.SeasonId
                        && w.WeekNumber < p.Week.WeekNumber)
            .ToList();

        var teams = new[]
        {
            (Id: match.HomeTeamId, Abbr: match.HomeTeam.Abbreviation),
            (Id: match.AwayTeamId, Abbr: match.AwayTeam.Abbreviation)
        };

        foreach (var team in teams)
        {
            var counts = new Dictionary<char, int> { ['W'] = 0, ['E'] = 0, ['L'] = 0 };
            foreach (var old in past.Where(q => q.Match.HomeTeamId == team.Id || q.Match.AwayTeamId == team.Id))
                counts[ResultType(old.PickAbbr, team.Abbr)]++;

            var max = counts.Values.Max();
            if (max < 1) continue;

            var best = counts.Where(kv => kv.Value == max).Select(kv => kv.Key).ToHashSet();
            if (best.Contains(ResultType(pick, team.Abbr))) return true;
        }

        return false;
    }

    /// <summary>W gana el equipo, E empate y L pierde el equipo.</summary>
    private static char ResultType(string pick, string teamAbbr)
    {
        var value = pick.Trim();
        if (value.Equals(Empate, Ci)) return 'E';
        return value.Equals(teamAbbr, Ci) ? 'W' : 'L';
    }

    private static List<CardSelection> Selections(IReadOnlyList<Match> targets, string?[] chosen) =>
        targets.Select((m, i) => new CardSelection(m.Id, chosen[i])).ToList();

    private static int PositionOf(string pick, Match match)
    {
        var value = pick.Trim();
        if (value.Equals(Empate, Ci)) return 1;
        return value.Equals(match.HomeTeam.Abbreviation, Ci) ? 0 : 2;
    }

    private static string OutcomeAt(int position, Match match) => position switch
    {
        0 => match.HomeTeam.Abbreviation,
        1 => Empate,
        _ => match.AwayTeam.Abbreviation
    };

    /// <summary>Abreviatura canónica del local, del visitante o «EMPATE»; null si no es válida para el partido.</summary>
    private static string? Canonical(string? raw, Match match, bool allowTie)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var value = raw.Trim();
        if (allowTie && value.Equals(Empate, Ci)) return Empate;
        if (value.Equals(match.HomeTeam.Abbreviation, Ci)) return match.HomeTeam.Abbreviation;
        if (value.Equals(match.AwayTeam.Abbreviation, Ci)) return match.AwayTeam.Abbreviation;
        return null;
    }

    /// <summary>Lunes a domingo en hora de México. Si ningún partido cae en domingo, cuentan los del último día.</summary>
    private static HashSet<int> SundayMatchIds(IReadOnlyList<Match> matches)
    {
        if (matches.Count == 0) return new HashSet<int>();

        var days = matches.Select(m => (m.Id, Day: LocalDate(m.DateUtc))).ToList();
        var anySunday = days.Any(d => d.Day.DayOfWeek == DayOfWeek.Sunday);
        var lastDay = days.Max(d => d.Day);

        return days
            .Where(d => anySunday ? d.Day.DayOfWeek == DayOfWeek.Sunday : d.Day == lastDay)
            .Select(d => d.Id)
            .ToHashSet();
    }

    private static DateTime LocalDate(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), MexicoZone).Date;

    // ---------------- Partidos y visibilidad (§6.6) ----------------

    private static bool IsOpenMatch(Match match, DateTime now) =>
        string.Equals(match.StatusState, StatusPre, Ci) && now < match.DateUtc;

    private static bool HasStarted(Match match, DateTime now) =>
        match.StatusState is StatusInProgress or StatusFinished || now >= match.DateUtc;

    /// <summary>Otros miembros: visible si ya empezó algún partido elegido; sin partidos, si la jornada ya empezó.</summary>
    private static bool IsVisible(CardUse use, Play p)
    {
        var selections = ParseSelections(use);
        if (selections.Count == 0) return p.Phase != PhaseBefore;

        return selections.Any(s => p.Matches.Any(m => m.Id == s.MatchId && HasStarted(m, p.Now)));
    }

    private static bool CanChooseReserved(CardUse use, IReadOnlyList<Match> matches, DateTime now)
    {
        if (use.EffectKey != ComodinKey || use.MatchId is not int matchId) return false;
        var match = matches.FirstOrDefault(m => m.Id == matchId);
        return match != null && IsOpenMatch(match, now);
    }

    // ---------------- Efectos disponibles ----------------

    private static List<PlayableEffectDto> BuildEffects(Play p)
    {
        return p.Copies
            .Where(c => !p.UsedCopyIds.Contains(c.Id) && CardCatalog.Exists(c.CardNumber))
            .GroupBy(c => CardCatalog.Get(c.CardNumber).EffectKey)
            .OrderBy(g => g.Min(c => c.CardNumber))
            .Select(g =>
            {
                var rule = CardEffectRules.Get(g.Key);
                var effect = CardCatalog.GetEffect(g.Key);
                var reason = EffectFailure(p, rule);

                return new PlayableEffectDto
                {
                    EffectKey = g.Key,
                    EffectName = effect.Name,
                    EffectText = effect.Text,
                    MinMatches = rule.MinMatches,
                    MaxMatches = rule.MaxMatches,
                    PickMode = rule.PickMode.ToString().ToUpperInvariant(),
                    UsesLeft = Math.Max(0, Math.Min(rule.MaxUses - p.UsesOf(g.Key), g.Count())),
                    CanUse = reason == null,
                    Reason = reason,
                    Cards = g.GroupBy(c => c.CardNumber)
                        .OrderBy(x => x.Key)
                        .Select(x =>
                        {
                            var def = CardCatalog.Get(x.Key);
                            return new PlayableCardDto
                            {
                                Number = x.Key,
                                Name = def.Name,
                                Rarity = CardCatalog.RarityCode(def.Rarity),
                                AvailableCopies = x.Count()
                            };
                        })
                        .ToList()
                };
            })
            .ToList();
    }

    // ---------------- DTOs y utilidades ----------------

    private static CardUseDto BuildUseDto(
        CardUse use,
        int cardNumber,
        string alias,
        string? avatarUrl,
        IEnumerable<CardSelection> selections,
        IEnumerable<Match> matches,
        IReadOnlyList<Pick> picks,
        IReadOnlyList<string> info,
        bool canChoose)
    {
        var matchList = matches.ToList();
        var card = CardCatalog.Exists(cardNumber) ? CardCatalog.Get(cardNumber) : null;
        var effect = CardCatalog.GetEffect(use.EffectKey);

        var items = new List<CardUseItemDto>();
        foreach (var selection in selections)
        {
            var match = matchList.FirstOrDefault(m => m.Id == selection.MatchId);
            if (match == null) continue;

            items.Add(new CardUseItemDto
            {
                MatchId = match.Id,
                HomeAbbr = match.HomeTeam.Abbreviation,
                AwayAbbr = match.AwayTeam.Abbreviation,
                OriginalPick = picks.FirstOrDefault(p => p.MemberId == use.MemberId && p.MatchId == match.Id)?.PickAbbr,
                CardPick = selection.PickAbbr
            });
        }

        return new CardUseDto
        {
            Id = use.Id,
            MemberId = use.MemberId,
            Alias = alias,
            AvatarUrl = avatarUrl,
            CardNumber = cardNumber,
            CardName = card?.Name ?? string.Empty,
            Rarity = card == null ? string.Empty : CardCatalog.RarityCode(card.Rarity),
            EffectKey = use.EffectKey,
            EffectName = effect.Name,
            Points = use.Points,
            Items = items,
            Info = info.ToList(),
            CanChoosePick = canChoose
        };
    }

    private static IReadOnlyList<CardSelection> ParseSelections(CardUse use) => CardSelection.Parse(use.SelectionJson);

    private static List<string> ParseInfo(CardUse use) =>
        string.IsNullOrWhiteSpace(use.InfoJson)
            ? new List<string>()
            : JsonSerializer.Deserialize<List<string>>(use.InfoJson) ?? new List<string>();

    private static IReadOnlyList<T> ListOf<T>(IEnumerable<T>? items) => items == null ? new List<T>() : items.ToList();

    private static Response<T> Fail<T>(string message) => new() { isSuccess = false, Message = message };

    private static Response<T> Ok<T>(T data, string message = "") => new() { isSuccess = true, Message = message, Data = data };

    private sealed record AuditPick(int MatchId, string PickAbbr);

    private sealed record EffectPlan(IReadOnlyList<CardSelection> Selections, IReadOnlyList<AuditPick> AuditPicks);

    /// <summary>Todo lo que la validación necesita de la jornada, cargado una sola vez por petición.</summary>
    private sealed class Play
    {
        public Quiniela Quiniela { get; init; } = null!;
        public QuinielaMember Membership { get; init; } = null!;
        public Week Week { get; init; } = null!;
        public IReadOnlyList<Match> Matches { get; init; } = Array.Empty<Match>();
        /// <summary>Picks de la jornada, de todos los miembros.</summary>
        public IReadOnlyList<Pick> WeekPicks { get; init; } = Array.Empty<Pick>();
        /// <summary>Picks de toda la quiniela (para la cábala y la distancia).</summary>
        public IReadOnlyList<Pick> QuinielaPicks { get; init; } = Array.Empty<Pick>();
        /// <summary>Usos activos del miembro en la quiniela, de todas las jornadas.</summary>
        public IReadOnlyList<CardUse> MemberUses { get; init; } = Array.Empty<CardUse>();
        /// <summary>Usos activos de la jornada, de todos los miembros.</summary>
        public IReadOnlyList<CardUse> WeekUses { get; init; } = Array.Empty<CardUse>();
        /// <summary>Copias activas del miembro en la quiniela.</summary>
        public IReadOnlyList<MemberCard> Copies { get; init; } = Array.Empty<MemberCard>();
        public IReadOnlySet<int> UsedCopyIds { get; init; } = new HashSet<int>();
        public IReadOnlySet<int> SundayMatchIds { get; init; } = new HashSet<int>();
        public DateTime Now { get; init; }
        public string Phase { get; init; } = PhaseClosed;
        public DateTime? Cierre { get; init; }
        public int? Gap { get; init; }
        public string? LeaderAlias { get; init; }
        public int? LeaderMemberId { get; init; }

        public bool IsOpen => Quiniela.IsActive && Quiniela.ArchivedAt == null;

        public bool UsedCardThisWeek => MemberUses.Any(u => u.WeekId == Week.Id);

        public int UsesOf(string effectKey) => MemberUses.Count(u => u.EffectKey == effectKey);

        public Pick? MyPickFor(int matchId) =>
            WeekPicks.FirstOrDefault(p => p.MemberId == Membership.Id && p.MatchId == matchId);

        public bool HasManualPick => WeekPicks.Any(p => p.MemberId == Membership.Id && !p.IsAutoFilled);
    }
}
