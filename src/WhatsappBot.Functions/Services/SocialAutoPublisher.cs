using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace WhatsappBot.Functions.Services;

/// <summary>
/// Seguro para la publicación en redes: cada pocos minutos mira en WordPress los inmuebles
/// publicados recientemente y publica en Facebook/Instagram los que el bot todavía no tiene
/// registrados. Así no depende solo del aviso de WordPress, que se pierde si el servicio
/// de Render estaba dormido o si el aviso falla.
/// </summary>
public class SocialAutoPublisher : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<SocialAutoPublisher> _logger;
    private readonly TimeSpan _intervalo;
    private readonly TimeSpan _ventana;

    public SocialAutoPublisher(IServiceScopeFactory scopes, IConfiguration config, ILogger<SocialAutoPublisher> logger)
    {
        _scopes = scopes;
        _logger = logger;
        _intervalo = TimeSpan.FromMinutes(
            int.TryParse(config["Social:RevisarCadaMinutos"], out var m) && m > 0 ? m : 5);
        _ventana = TimeSpan.FromHours(
            int.TryParse(config["Social:RevisarHorasAtras"], out var h) && h > 0 ? h : 72);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Dejar que el servicio termine de arrancar.
        try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { return; }

        while (!ct.IsCancellationRequested)
        {
            try { await RevisarAsync(); }
            catch (Exception ex) { _logger.LogError(ex, "Error revisando inmuebles nuevos en WordPress"); }

            try { await Task.Delay(_intervalo, ct); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task RevisarAsync()
    {
        await using var scope = _scopes.CreateAsyncScope();
        var publisher = scope.ServiceProvider.GetRequiredService<SocialPublisher>();
        var repo = scope.ServiceProvider.GetRequiredService<ISocialPostRepository>();

        if (!publisher.Configurado) return;

        foreach (var id in await publisher.BuscarRecientesAsync(_ventana))
        {
            // Solo los que nunca se intentaron: los que tienen error no se reintentan solos
            // (se re-publican a mano desde el panel) para no llenar las redes de duplicados.
            if (await repo.ObtenerAsync(id) is not null) continue;

            _logger.LogInformation("Inmueble {PostId} sin publicar en redes: publicando ahora.", id);
            var r = await publisher.PublicarAsync(id);
            _logger.LogInformation("Inmueble {PostId}: {Estado} {Error}", id, r.Estado, r.Error);
        }
    }
}
