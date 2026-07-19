using System.Collections.ObjectModel;

namespace SelectionAssistant.Core.Skills;

public sealed class SkillRegistry
{
    private readonly List<SkillDefinition> _skills;

    private SkillRegistry(IEnumerable<SkillDefinition> skills)
    {
        _skills = skills.ToList();
        All = new ReadOnlyCollection<SkillDefinition>(_skills);
    }

    public IReadOnlyList<SkillDefinition> All { get; }

    public IReadOnlyList<SkillDefinition> ToolbarSkills =>
        All.Where(x => x.IsEnabled).OrderBy(x => x.Order).Take(5).ToArray();

    public static SkillRegistry CreateDefault() => new(BuiltInSkills.All);

    public void Add(SkillDefinition skill)
    {
        Validate(skill);
        if (_skills.Any(x => x.Id == skill.Id))
        {
            throw new SkillValidationException("技能 ID 已存在");
        }

        _skills.Add(skill);
    }

    public void Update(SkillDefinition skill)
    {
        Validate(skill);
        var index = _skills.FindIndex(x => x.Id == skill.Id);
        if (index < 0)
        {
            throw new SkillValidationException("技能不存在");
        }

        _skills[index] = skill;
    }

    public void Delete(Guid id)
    {
        if (BuiltInSkills.All.Any(x => x.Id == id))
        {
            throw new SkillValidationException("内置技能不能删除");
        }

        var index = _skills.FindIndex(x => x.Id == id);
        if (index >= 0)
        {
            _skills.RemoveAt(index);
        }
    }

    public void Reorder(IReadOnlyList<Guid> ids)
    {
        var seen = new HashSet<Guid>();
        var reordered = new List<SkillDefinition>(_skills.Count);

        foreach (var id in ids)
        {
            if (!seen.Add(id))
            {
                continue;
            }

            var skill = _skills.FirstOrDefault(x => x.Id == id);
            if (skill is not null)
            {
                reordered.Add(skill);
            }
        }

        reordered.AddRange(_skills.Where(x => seen.Add(x.Id)));

        _skills.Clear();
        _skills.AddRange(reordered.Select((skill, index) => skill with { Order = index }));
    }

    public void RestoreBuiltIn(Guid id)
    {
        var defaultSkill = BuiltInSkills.All.SingleOrDefault(x => x.Id == id);
        if (defaultSkill is null)
        {
            throw new SkillValidationException("不是内置技能");
        }

        var index = _skills.FindIndex(x => x.Id == id);
        if (index < 0)
        {
            _skills.Add(defaultSkill);
        }
        else
        {
            _skills[index] = defaultSkill with { Order = _skills[index].Order };
        }
    }

    private static void Validate(SkillDefinition skill)
    {
        if (string.IsNullOrWhiteSpace(skill.Name) || skill.Name.Length > 20)
        {
            throw new SkillValidationException("名称必须为 1..20 个字符");
        }

        if (!IconCatalog.Keys.Contains(skill.IconKey))
        {
            throw new SkillValidationException("图标必须来自 IconCatalog.Keys");
        }

        if (string.IsNullOrEmpty(skill.PromptTemplate) || skill.PromptTemplate.Length > 10_000)
        {
            throw new SkillValidationException("提示词必须为 1..10_000 个字符");
        }

        if (!skill.PromptTemplate.Contains("{selection}", StringComparison.Ordinal))
        {
            throw new SkillValidationException("提示词必须包含 {selection}");
        }
    }
}
