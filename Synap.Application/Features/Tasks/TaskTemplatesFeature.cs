using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Domain;
using Synap.Shared.Application;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Application.Features.Tasks;

public sealed record TaskTemplateDto(Guid Id, string Name, IReadOnlyList<TaskTemplateItem> Tasks)
{
    public static TaskTemplateDto From(TaskTemplate template) => new(template.Id.Value, template.Name, template.Tasks);
}

public sealed record TaskTemplateInput(string? Name, IReadOnlyList<TaskTemplateItemInput>? Tasks);

/// <summary>Cuántas tareas se crearon al usar una plantilla.</summary>
public sealed record AppliedTemplate(int Created);

/// <summary>Las plantillas del usuario, completas y por nombre (plantillas-de-tareas design.md D3).</summary>
public sealed record ListTaskTemplatesQuery : IQuery<IReadOnlyList<TaskTemplateDto>>;

public sealed record CreateTaskTemplateCommand(TaskTemplateInput Input) : ICommand<TaskTemplateDto>;

public sealed record UpdateTaskTemplateCommand(Guid TemplateId, TaskTemplateInput Input) : ICommand<TaskTemplateDto>;

public sealed record DeleteTaskTemplateCommand(Guid TemplateId) : ICommand;

/// <summary>Crea en el elemento todas las tareas de la plantilla, o ninguna.</summary>
public sealed record ApplyTaskTemplateCommand(Guid TemplateId, Guid AreaId, DateOnly? Date) : ICommand<AppliedTemplate>;

public sealed class ListTaskTemplatesQueryHandler : IQueryHandler<ListTaskTemplatesQuery, IReadOnlyList<TaskTemplateDto>>
{
    private readonly ITaskTemplateRepository _templates;
    private readonly IUserContext _userContext;

    public ListTaskTemplatesQueryHandler(ITaskTemplateRepository templates, IUserContext userContext)
    {
        _templates = templates;
        _userContext = userContext;
    }

    public async Task<Result<IReadOnlyList<TaskTemplateDto>>> Handle(ListTaskTemplatesQuery request, CancellationToken cancellationToken)
    {
        var templates = await _templates.ListByUserAsync(_userContext.RequireUserId(), cancellationToken);
        return Result.Success<IReadOnlyList<TaskTemplateDto>>([.. templates
            .OrderBy(t => t.Name, StringComparer.InvariantCultureIgnoreCase)
            .ThenBy(t => t.FechaCreacion)
            .Select(TaskTemplateDto.From)]);
    }
}

public sealed class TaskTemplateCommandHandlers :
    ICommandHandler<CreateTaskTemplateCommand, TaskTemplateDto>,
    ICommandHandler<UpdateTaskTemplateCommand, TaskTemplateDto>,
    ICommandHandler<DeleteTaskTemplateCommand>,
    ICommandHandler<ApplyTaskTemplateCommand, AppliedTemplate>
{
    private readonly ITaskTemplateRepository _templates;
    private readonly IWorkTaskWriteRepository _tasks;
    private readonly IAreaReadRepository _areas;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public TaskTemplateCommandHandlers(
        ITaskTemplateRepository templates, IWorkTaskWriteRepository tasks, IAreaReadRepository areas, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _templates = templates;
        _tasks = tasks;
        _areas = areas;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<TaskTemplateDto>> Handle(CreateTaskTemplateCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        if (await _templates.CountAsync(userId, cancellationToken) >= TaskTemplate.MaxPerUser)
        {
            return Result.Failure<TaskTemplateDto>(TaskTemplate.TooMany);
        }

        var created = TaskTemplate.Create(UserId.CreateFromDatabase(userId), request.Input.Name, request.Input.Tasks);
        if (created.IsFailure) return Result.Failure<TaskTemplateDto>(created.Error);

        await _templates.CreateAsync(created.Value, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(TaskTemplateDto.From(created.Value));
    }

    public async Task<Result<TaskTemplateDto>> Handle(UpdateTaskTemplateCommand request, CancellationToken cancellationToken)
    {
        var template = await _templates.GetOwnedAsync(request.TemplateId, _userContext.RequireUserId(), cancellationToken);
        if (template is null) return Result.Failure<TaskTemplateDto>(TaskTemplate.NotFound);

        var edited = template.Edit(request.Input.Name, request.Input.Tasks, DateTime.UtcNow);
        if (edited.IsFailure) return Result.Failure<TaskTemplateDto>(edited.Error);

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(TaskTemplateDto.From(template));
    }

    public async Task<Result> Handle(DeleteTaskTemplateCommand request, CancellationToken cancellationToken)
    {
        var template = await _templates.GetOwnedAsync(request.TemplateId, _userContext.RequireUserId(), cancellationToken);
        if (template is null) return Result.Failure(TaskTemplate.NotFound);

        _templates.Delete(template);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<AppliedTemplate>> Handle(ApplyTaskTemplateCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var template = await _templates.GetOwnedAsync(request.TemplateId, userId, cancellationToken);
        if (template is null) return Result.Failure<AppliedTemplate>(TaskTemplate.NotFound);

        var area = await TaskAreas.WritableAsync(_areas, userId, request.AreaId, Area.ArchivedParent, cancellationToken);
        if (area.IsFailure) return Result.Failure<AppliedTemplate>(area.Error);

        // Sin fecha llega el valor por defecto, que queda fuera del intervalo válido.
        var tasks = template.BuildTasks(area.Value, request.Date ?? default);
        if (tasks.IsFailure) return Result.Failure<AppliedTemplate>(tasks.Error);

        foreach (var task in tasks.Value)
        {
            await _tasks.CreateAsync(task, cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(new AppliedTemplate(tasks.Value.Count));
    }
}
