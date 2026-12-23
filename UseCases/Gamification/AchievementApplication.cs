using Common;
using Domain.Common;
using Domain.Entities;
using Domain.Gamification;
using DTO.Gamification;
using Interface.Persistence;
using Interface.UseCases;
using UseCases.Scoring;

namespace UseCases.Gamification;

/// <summary>SPEC-013 / SPEC-025: evaluacion, entrega y consulta de trofeos por niveles (por temporada).</summary>
public class AchievementApplication : IAchievementApplication
{
    private const string PostponedState = "postponed";

    private readonly IUnitOfWork _unitOfWork;
    private readonly AchievementEvaluator _evaluator;

    public AchievementApplication(IUnitOfWork unitOfWork, ScoringEngine? scoringEngine = null)
    {
        _unitOfWork = unitOfWork;
        _evaluator = new AchievementEvaluator(scoringEngine);
    }

    public async Task EvaluateWeekAsync(int quinielaId, int weekId)
    {
        var week = await _unitOfWork.Weeks.GetAsync(weekId);
        if (week == null) return;
        int seasonId = week.SeasonId;

        var (members, progressByMember) = await MeasureAsync(quinielaId, seasonId);

        foreach (var member in members)
        {
            var codes = progressByMember.TryGetValue(member.Id, out var progress)
                ? AchievementEvaluator.CodesFor(progress)
                : new HashSet<string>();

            // Recorre el catalogo (orden estable: los toasts salen en orden).
            foreach (var definition in AchievementCatalog.All)
            {
                if (codes.Contains(definition.Code))
                {
                    await TryInsertAsync(member.UserId, definition.Code, quinielaId, seasonId);
                }
            }

            // R-6: Coleccionista se evalua despues de otorgar los niveles de esta pasada, contando los ganados antes.
            if (await MeetsCollectorRequirementsAsync(member.UserId, codes, seasonId))
            {
                await TryInsertAsync(member.UserId, AchievementCatalog.Coleccionista, quinielaId, seasonId);
            }
        }
    }

    public async Task<bool> GrantAsync(int userId, string code, int quinielaId, int seasonId)
    {
        var definition = AchievementCatalog.Find(code);
        if (definition == null) return false;
        return await TryInsertAsync(userId, definition.Code, quinielaId, seasonId);
    }

    private async Task<bool> TryInsertAsync(int userId, string code, int quinielaId, int seasonId)
    {
        if (await _unitOfWork.Achievements.ExistsAsync(userId, code, seasonId)) return false;

        try
        {
            await _unitOfWork.Achievements.InsertAsync(new UserAchievement
            {
                UserId = userId,
                Code = code,
                QuinielaId = quinielaId,
                SeasonId = seasonId,
                UnlockedAt = DateTime.UtcNow,
                IsSeen = false,
                Active = true
            });
            return true;
        }
        catch (Exception)
        {
            // Carrera: otra calificacion concurrente inserto el mismo (UserId, Code, SeasonId) y el indice unico rechazo este insert.
            // Si el trofeo ya existe no es un error y la pasada sigue; si no existe, el fallo es otro y se propaga.
            if (await _unitOfWork.Achievements.ExistsAsync(userId, code, seasonId)) return false;
            throw;
        }
    }

    /// <summary>
    /// Mide una quiniela en una temporada: solo jornadas regulares (R-3), partidos reales en una sola consulta
    /// (sin pospuestos) y el progreso de cada miembro.
    /// </summary>
    private async Task<(List<QuinielaMember> Members, Dictionary<int, MemberProgress> Progress)> MeasureAsync(int quinielaId, int seasonId)
    {
        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        League? league = null;
        if (quiniela?.LeagueId is int leagueId)
        {
            league = await _unitOfWork.Leagues.GetAsync(leagueId);
        }

        // ESPN: la Liguilla se decide por el numero de jornada (IsPlayoffWeek). Proveedores propios: por la etapa eliminatoria.
        var knockoutStageIds = await KnockoutStageIdsAsync(league, seasonId);

        var seasonPicks = (await _unitOfWork.Picks.GetAllPicksForQuinielaAsync(quinielaId))
            .Where(p => p.Match?.Week is { } week
                        && week.SeasonId == seasonId
                        && league?.IsPlayoffWeek(week.WeekNumber) != true
                        && !(week.StageId is int stageId && knockoutStageIds.Contains(stageId)))
            .ToList();
        var members = (await _unitOfWork.QuinielaMembers.GetMembersAsync(quinielaId)).ToList();
        var awards = (await _unitOfWork.WeeklyAwards.GetAllAwardsForQuinielaAsync(quinielaId)).ToList();

        var realMatchIdsByWeek = await RealMatchIdsBySeasonAsync(seasonId, seasonPicks);
        var progress = _evaluator.Measure(members, seasonPicks, awards, realMatchIdsByWeek);
        return (members, progress);
    }

    /// <summary>Etapas eliminatorias de una liga de proveedor propio. Las ligas ESPN no consultan etapas.</summary>
    private async Task<HashSet<int>> KnockoutStageIdsAsync(League? league, int seasonId)
    {
        var ids = new HashSet<int>();
        if (league is not { UsesEspn: false }) return ids;

        var stages = await _unitOfWork.Stages.GetBySeasonAsync(seasonId);
        if (stages == null) return ids;

        foreach (var stage in stages.Where(s => StageKinds.IsKnockout(s.Kind)))
        {
            ids.Add(stage.Id);
        }
        return ids;
    }

    /// <summary>
    /// Partidos reales por jornada de la temporada (sin pospuestos), con una sola consulta.
    /// Una jornada con picks que no aparece en el resultado se toma con conjunto vacio.
    /// </summary>
    private async Task<Dictionary<int, HashSet<int>>> RealMatchIdsBySeasonAsync(int seasonId, IEnumerable<Pick> seasonPicks)
    {
        var matches = await _unitOfWork.Matches.GetBySeasonIdAsync(seasonId);
        var realMatchIdsByWeek = matches
            .Where(m => !string.Equals(m.StatusState, PostponedState, StringComparison.OrdinalIgnoreCase))
            .GroupBy(m => m.WeekId)
            .ToDictionary(g => g.Key, g => g.Select(m => m.Id).ToHashSet());

        foreach (var weekKey in seasonPicks.Select(AchievementEvaluator.WeekKey).Distinct())
        {
            realMatchIdsByWeek.TryAdd(weekKey, new HashSet<int>());
        }

        return realMatchIdsByWeek;
    }

    /// <summary>R-6: cada requisito de Coleccionista esta en esta pasada o ya existe en la temporada.</summary>
    private async Task<bool> MeetsCollectorRequirementsAsync(int userId, HashSet<string> codesThisPass, int seasonId)
    {
        foreach (var requirement in AchievementCatalog.CollectorRequirements)
        {
            if (codesThisPass.Contains(requirement.Code)) continue;
            if (!await _unitOfWork.Achievements.ExistsAsync(userId, requirement.Code, seasonId)) return false;
        }
        return true;
    }

    public async Task<Response<IEnumerable<AchievementDto>>> GetUnseenAsync(int userId)
    {
        // R-9: los codigos fuera del catalogo actual no se muestran.
        var unseen = (await _unitOfWork.Achievements.GetUnseenAsync(userId))
            .Where(a => AchievementCatalog.Find(a.Code) != null)
            .ToList();
        return new Response<IEnumerable<AchievementDto>>
        {
            isSuccess = true,
            Message = "Trofeos nuevos obtenidos correctamente.",
            Data = unseen.Select(ToDto).ToList()
        };
    }

    public async Task<Response<AchievementDto>> AcknowledgeAsync(int userId, int achievementId)
    {
        var response = new Response<AchievementDto>();
        var achievement = await _unitOfWork.Achievements.GetByIdAsync(achievementId);
        if (achievement == null || achievement.UserId != userId)
        {
            response.isSuccess = false;
            response.Message = "Trofeo no encontrado.";
            return response;
        }

        if (!achievement.IsSeen)
        {
            achievement.IsSeen = true;
            achievement.SeenAt = DateTime.UtcNow;
            await _unitOfWork.Achievements.UpdateAsync(achievement);
        }

        response.isSuccess = true;
        response.Message = "Trofeo confirmado.";
        response.Data = ToDto(achievement);
        return response;
    }

    public async Task<Response<AchievementShowcaseDto>> GetShowcaseAsync(int userId, int? seasonId)
    {
        var response = new Response<AchievementShowcaseDto>();
        var user = await _unitOfWork.Users.GetAsync(userId);
        if (user == null)
        {
            response.isSuccess = false;
            response.Message = "Usuario no encontrado.";
            return response;
        }

        // R-9: los trofeos cuyo codigo no existe en el catalogo se ignoran por completo.
        var all = (await _unitOfWork.Achievements.GetByUserAsync(userId))
            .Where(a => AchievementCatalog.Find(a.Code) != null)
            .ToList();

        int? effectiveSeasonId = seasonId ?? await ResolveLatestSeasonIdAsync(userId);

        var showcase = new AchievementShowcaseDto
        {
            EquippedTitleCode = user.EquippedTitleCode,
            EquippedTitle = string.IsNullOrWhiteSpace(user.EquippedTitleCode)
                ? null
                : AchievementCatalog.Find(user.EquippedTitleCode)?.TitleName
        };

        // Temporadas con trofeos (con su Gamerscore), de la mas reciente a la mas antigua.
        // Mismo criterio que ResolveLatestSeasonIdAsync: Year descendente, desempate por Id descendente.
        var seasonEntries = new List<(int Id, int Year, SeasonScoreDto Dto)>();
        foreach (var group in all.GroupBy(a => a.SeasonId))
        {
            var season = await _unitOfWork.Seasons.GetAsync(group.Key);
            seasonEntries.Add((group.Key, season?.Year ?? int.MinValue, new SeasonScoreDto
            {
                SeasonId = group.Key,
                SeasonName = season?.Name ?? $"Temporada {group.Key}",
                Gamerscore = group.Sum(GamerscoreOf)
            }));
        }
        showcase.AvailableSeasons.AddRange(seasonEntries.OrderByDescending(e => e.Year).ThenByDescending(e => e.Id).Select(e => e.Dto));

        var unlocked = effectiveSeasonId.HasValue
            ? all.Where(a => a.SeasonId == effectiveSeasonId.Value).ToList()
            : new List<UserAchievement>();

        int gamerscore = unlocked.Sum(GamerscoreOf);
        showcase.SeasonId = effectiveSeasonId;
        if (effectiveSeasonId.HasValue)
        {
            var season = await _unitOfWork.Seasons.GetAsync(effectiveSeasonId.Value);
            showcase.SeasonName = season?.Name ?? $"Temporada {effectiveSeasonId.Value}";
        }
        showcase.Gamerscore = gamerscore;
        showcase.Level = AchievementCatalog.LevelFor(gamerscore);
        showcase.NextLevelAt = AchievementCatalog.NextLevelAt(gamerscore);
        showcase.Unlocked = unlocked.OrderBy(a => a.UnlockedAt).Select(ToDto).ToList();

        var unlockedCodes = unlocked.Select(a => a.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        showcase.Locked = AchievementCatalog.All
            .Where(d => !unlockedCodes.Contains(d.Code))
            .Select(d => new LockedAchievementDto
            {
                Code = d.Code,
                Name = d.Name,
                Description = d.Description,
                Tier = d.Tier,
                Gamerscore = d.Gamerscore,
                Family = d.Family,
                Target = d.Target
            })
            .ToList();

        showcase.Families = await BuildFamiliesAsync(userId, effectiveSeasonId, unlockedCodes);

        response.isSuccess = true;
        response.Message = "Vitrina obtenida correctamente.";
        response.Data = showcase;
        return response;
    }

    /// <summary>
    /// Progreso por familia. NextTarget es el nivel mas bajo que el usuario no tiene en la temporada.
    /// Current es el mejor valor entre sus quinielas (R-8), limitado a NextTarget - 1 para no mostrar una meta ganada.
    /// </summary>
    private async Task<List<FamilyProgressDto>> BuildFamiliesAsync(int userId, int? seasonId, HashSet<string> unlockedCodes)
    {
        var best = await BestProgressByFamilyAsync(userId, seasonId);
        var families = new List<FamilyProgressDto>();

        foreach (var family in AchievementCatalog.Families)
        {
            var next = AchievementCatalog.LevelsOf(family.Key).FirstOrDefault(l => !unlockedCodes.Contains(l.Code));
            int raw = best.GetValueOrDefault(family.Key);
            int current = next?.Target is int nextTarget ? Math.Min(raw, nextTarget - 1) : raw;

            families.Add(new FamilyProgressDto
            {
                Key = family.Key,
                Name = family.Name,
                Metric = family.Metric,
                Unit = family.Unit,
                Current = current,
                NextTarget = next?.Target,
                NextTier = next?.Tier
            });
        }

        return families;
    }

    /// <summary>Mejor valor por familia entre las quinielas con gamificacion activa de la temporada (R-8: maximo, nunca suma).</summary>
    private async Task<Dictionary<string, int>> BestProgressByFamilyAsync(int userId, int? seasonId)
    {
        var best = new Dictionary<string, int>();
        if (seasonId is not int season) return best;

        var quinielas = (await _unitOfWork.Quinielas.GetUserQuinielasAsync(userId))
            .Where(q => q.GamificationEnabled && q.SeasonId == season)
            .ToList();

        foreach (var quiniela in quinielas)
        {
            var (members, progress) = await MeasureAsync(quiniela.Id, season);
            var me = members.FirstOrDefault(m => m.UserId == userId);
            if (me == null || !progress.TryGetValue(me.Id, out var mine)) continue;

            foreach (var family in AchievementCatalog.Families)
            {
                int value = mine.Values.TryGetValue(family.Key, out var v) ? v : 0;
                best[family.Key] = Math.Max(best.GetValueOrDefault(family.Key), value);
            }
        }

        return best;
    }

    public async Task<Response<AchievementShowcaseDto>> EquipTitleAsync(int userId, string? code)
    {
        var response = new Response<AchievementShowcaseDto>();
        var user = await _unitOfWork.Users.GetAsync(userId);
        if (user == null)
        {
            response.isSuccess = false;
            response.Message = "Usuario no encontrado.";
            return response;
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            user.EquippedTitleCode = null;
        }
        else
        {
            var definition = AchievementCatalog.Find(code);
            var owned = (await _unitOfWork.Achievements.GetByUserAsync(userId)).ToList();
            bool unlocked = definition?.TitleName != null
                            && owned.Any(a => string.Equals(a.Code, definition.Code, StringComparison.OrdinalIgnoreCase));
            if (!unlocked)
            {
                response.isSuccess = false;
                response.Message = "No has desbloqueado ese título.";
                return response;
            }

            user.EquippedTitleCode = definition!.Code;
        }

        await _unitOfWork.Users.UpdateAsync(user);
        return await GetShowcaseAsync(userId, null);
    }

    /// <summary>Temporada mas reciente de las quinielas con gamificacion activa donde el usuario es miembro.</summary>
    private async Task<int?> ResolveLatestSeasonIdAsync(int userId)
    {
        var quinielas = (await _unitOfWork.Quinielas.GetUserQuinielasAsync(userId))
            .Where(q => q.GamificationEnabled && q.SeasonId.HasValue)
            .Select(q => q.SeasonId!.Value)
            .Distinct()
            .ToList();
        if (quinielas.Count == 0) return null;
        if (quinielas.Count == 1) return quinielas[0];

        int? best = null;
        int bestYear = int.MinValue;
        foreach (var id in quinielas)
        {
            var season = await _unitOfWork.Seasons.GetAsync(id);
            int year = season?.Year ?? int.MinValue;
            if (best == null || year > bestYear || (year == bestYear && id > best))
            {
                best = id;
                bestYear = year;
            }
        }
        return best;
    }

    private static int GamerscoreOf(UserAchievement a) => AchievementCatalog.Find(a.Code)?.Gamerscore ?? 0;

    private static AchievementDto ToDto(UserAchievement a)
    {
        var def = AchievementCatalog.Find(a.Code);
        return new AchievementDto
        {
            Id = a.Id,
            Code = a.Code,
            Name = def?.Name ?? a.Code,
            Description = def?.Description ?? string.Empty,
            Tier = def?.Tier ?? string.Empty,
            Gamerscore = def?.Gamerscore ?? 0,
            TitleName = def?.TitleName,
            Family = def?.Family,
            SeasonId = a.SeasonId,
            UnlockedAt = a.UnlockedAt,
            IsSeen = a.IsSeen
        };
    }
}
