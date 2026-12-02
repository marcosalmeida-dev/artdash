// CEP lookups in the browser (ViaCEP: free, allows CORS). Map positions come from the server's geocoder
// (/api/geocoding), which respects the provider's rate limit and checks the city of every result.

async function getJson(url, timeoutMs = 8000) {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), timeoutMs);
    try {
        const response = await fetch(url, { signal: controller.signal, headers: { 'Accept': 'application/json' } });
        return response.ok ? await response.json() : null;
    } catch {
        return null;
    } finally {
        clearTimeout(timer);
    }
}

/** ViaCEP. Returns null for an unknown CEP ({ erro: true } or "true"). */
export async function cep(digits) {
    const data = await getJson(`https://viacep.com.br/ws/${encodeURIComponent(digits)}/json/`);
    if (!data || data.erro === true || data.erro === 'true') return null;
    return data;
}
