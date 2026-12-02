// Leaflet + OpenStreetMap maps for LeafletMap.razor. Several maps can live on one page: each is keyed by
// its container id. Leaflet itself is loaded from a CDN in App.razor; on a slow network the circuit can
// call in before it arrives, so every entry point waits for the global `L` first (artstore-fs lesson).

const maps = new Map(); // id -> { map, markers: Map<key, marker>, trail: polyline|null, areas: layerGroup|null, editor, picker }

function whenLeafletReady(timeoutMs = 8000) {
    return new Promise((resolve) => {
        if (typeof L !== 'undefined') { resolve(true); return; }
        const start = Date.now();
        const timer = setInterval(() => {
            if (typeof L !== 'undefined') { clearInterval(timer); resolve(true); }
            else if (Date.now() - start > timeoutMs) { clearInterval(timer); resolve(false); }
        }, 100);
    });
}

function cssVar(name, fallback) {
    const value = getComputedStyle(document.documentElement).getPropertyValue(name).trim();
    return value || fallback;
}

function escapeHtml(text) {
    const div = document.createElement('div');
    div.textContent = text ?? '';
    return div.innerHTML;
}

const VEHICLE_SVG = '<svg viewBox="0 0 24 24" width="18" height="18" fill="currentColor" aria-hidden="true">'
    + '<path d="M20 8h-3V4H3c-1.1 0-2 .9-2 2v11h2c0 1.66 1.34 3 3 3s3-1.34 3-3h6c0 1.66 1.34 3 3 3s3-1.34 3-3h2v-5l-3-4zM6 18.5c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5zm13.5-9 1.96 2.5H17V9.5h2.5zM18 18.5c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5z"/></svg>';

const STORE_SVG = '<svg viewBox="0 0 24 24" width="16" height="16" fill="currentColor" aria-hidden="true">'
    + '<path d="M20 4H4v2h16V4zm1 10v-2l-1-5H4l-1 5v2h1v6h10v-6h4v6h2v-6h1zm-9 4H6v-4h6v4z"/></svg>';

/** Teardrop pin with a centred label (stop number, "A"). */
function pin(color, label) {
    return L.divIcon({
        className: 'ad-map-pin',
        html: `<div class="ad-map-pin__drop" style="background:${color}"></div>`
            + `<span class="ad-map-pin__label">${escapeHtml(label ?? '')}</span>`,
        iconSize: [30, 42],
        iconAnchor: [15, 30],
        popupAnchor: [0, -28]
    });
}

/**
 * A vehicle reported by the tracker (BMS): the status ("tracker-moving", "tracker-idle", "tracker-parked",
 * "tracker-offline") picks the colour in app.css, and a moving vehicle shows an arrow pointing where it heads.
 */
function trackerIcon(marker) {
    const status = marker.kind.substring('tracker-'.length);
    const heading = Number(marker.heading);
    const arrow = status === 'moving' && marker.heading !== null && marker.heading !== undefined && Number.isFinite(heading)
        ? `<span class="ad-map-tracker__arrow" style="transform:rotate(${heading}deg)"></span>`
        : '';

    return L.divIcon({
        className: `ad-map-tracker ad-map-tracker--${status}`,
        html: `${arrow}<div class="ad-map-tracker__dot">${VEHICLE_SVG}</div>`
            + (marker.label ? `<span class="ad-map-vehicle__tag">${escapeHtml(marker.label)}</span>` : ''),
        iconSize: [34, 34],
        iconAnchor: [17, 17],
        popupAnchor: [0, -17]
    });
}

function isVehicleKind(kind) {
    return kind === 'vehicle' || (typeof kind === 'string' && kind.startsWith('tracker-'));
}

function popupHtml(text) {
    return escapeHtml(text).replace(/\n/g, '<br>');
}

function iconFor(marker) {
    const primary = cssVar('--ad-primary', '#2F6FED');
    if (typeof marker.kind === 'string' && marker.kind.startsWith('tracker-')) {
        return trackerIcon(marker);
    }

    switch (marker.kind) {
        case 'vehicle':
            return L.divIcon({
                className: 'ad-map-vehicle',
                html: `<div class="ad-map-vehicle__dot" style="background:${primary}">${VEHICLE_SVG}</div>`
                    + (marker.label ? `<span class="ad-map-vehicle__tag">${escapeHtml(marker.label)}</span>` : ''),
                iconSize: [36, 36],
                iconAnchor: [18, 18],
                popupAnchor: [0, -18]
            });
        case 'me':
            return L.divIcon({
                className: 'ad-map-me',
                html: '<div class="ad-map-me__dot"></div>',
                iconSize: [18, 18],
                iconAnchor: [9, 9]
            });
        case 'store':
            return L.divIcon({
                className: 'ad-map-store',
                html: `<div class="ad-map-store__dot" style="background:${cssVar('--ad-secondary', '#0F172A')}">${STORE_SVG}</div>`,
                iconSize: [30, 30],
                iconAnchor: [15, 15],
                popupAnchor: [0, -15]
            });
        case 'stop-done':
            return pin('#2E7D32', marker.label);
        case 'stop-failed':
            return pin('#D32F2F', marker.label);
        case 'stop':
            return pin(primary, marker.label);
        default: // destination
            return pin(cssVar('--ad-accent', '#F59E0B'), marker.label ?? '');
    }
}

function addMarker(entry, marker) {
    const leafletMarker = L.marker([marker.latitude, marker.longitude], {
        icon: iconFor(marker),
        zIndexOffset: isVehicleKind(marker.kind) ? 1000 : 0,
        keyboard: false
    }).addTo(entry.map);

    if (marker.popup) {
        leafletMarker.bindPopup(popupHtml(marker.popup));
    }

    leafletMarker._adKind = marker.kind;
    leafletMarker._adLabel = marker.label;
    leafletMarker._adHeading = marker.heading;
    entry.markers.set(marker.key, leafletMarker);
    return leafletMarker;
}

/** Moves an existing marker (redrawing its icon only when its look changed) or adds a new one. */
function updateMarker(entry, marker) {
    const existing = entry.markers.get(marker.key);
    if (!existing) {
        addMarker(entry, marker);
        return;
    }

    existing.setLatLng([marker.latitude, marker.longitude]);

    // Only tracker icons draw the heading; other kinds just move.
    const headingChanged = isVehicleKind(marker.kind) && marker.kind !== 'vehicle' && existing._adHeading !== marker.heading;
    if (existing._adKind !== marker.kind || existing._adLabel !== marker.label || headingChanged) {
        existing.setIcon(iconFor(marker));
        existing.setZIndexOffset(isVehicleKind(marker.kind) ? 1000 : 0);
        existing._adKind = marker.kind;
        existing._adLabel = marker.label;
        existing._adHeading = marker.heading;
    }

    if (marker.popup) {
        if (existing.getPopup()) existing.setPopupContent(popupHtml(marker.popup));
        else existing.bindPopup(popupHtml(marker.popup));
    }
}

function fitEntry(entry) {
    const points = [];
    entry.markers.forEach((m) => points.push(m.getLatLng()));
    if (entry.trail) {
        entry.trail.getLatLngs().forEach((p) => points.push(p));
    }
    if (entry.areas) {
        entry.areas.eachLayer((layer) => {
            if (layer.getLatLngs) layer.getLatLngs().flat(2).forEach((p) => points.push(p));
        });
    }
    if (entry.editor) {
        entry.editor.points.forEach((p) => points.push(L.latLng(p[0], p[1])));
    }

    // Not animated: while a zoom animation runs Leaflet drops any new view, so the second of two quick fits
    // (markers, then areas) was lost and the vehicle map stayed on the store with the routes off screen.
    if (points.length === 1) {
        entry.map.setView(points[0], Math.max(entry.map.getZoom(), 15), { animate: false });
    } else if (points.length > 1) {
        entry.map.fitBounds(L.latLngBounds(points), { padding: [40, 40], maxZoom: 16, animate: false });
    }
}

export async function create(id, latitude, longitude, zoom) {
    if (!(await whenLeafletReady())) return false;

    const element = document.getElementById(id);
    if (!element) return false;

    destroy(id);

    const map = L.map(element, { zoomControl: true, attributionControl: true })
        .setView([latitude, longitude], zoom || 13);

    L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', {
        attribution: '© OpenStreetMap',
        maxZoom: 19
    }).addTo(map);

    maps.set(id, { map, markers: new Map(), trail: null, areas: null, editor: null, picker: null });

    // A container that was just rendered (dialogs, tabs) can be measured before it has its final size.
    setTimeout(() => map.invalidateSize(), 200);
    return true;
}

/** Replaces all markers. */
export function setMarkers(id, markers, fit) {
    const entry = maps.get(id);
    if (!entry) return;

    entry.markers.forEach((m) => m.remove());
    entry.markers.clear();
    (markers || []).forEach((marker) => addMarker(entry, marker));

    if (fit) fitEntry(entry);
}

/** Adds or moves one marker (live GPS updates). */
export function upsertMarker(id, marker, follow) {
    const entry = maps.get(id);
    if (!entry) return;

    updateMarker(entry, marker);

    if (follow) entry.map.panTo([marker.latitude, marker.longitude]);
}

/** Adds or moves several markers in one call (a block of tracker positions). */
export function upsertMarkers(id, markers) {
    const entry = maps.get(id);
    if (!entry) return;

    (markers || []).forEach((marker) => updateMarker(entry, marker));
}

export function removeMarkers(id, keys) {
    const entry = maps.get(id);
    if (!entry) return;

    (keys || []).forEach((key) => {
        const marker = entry.markers.get(key);
        if (marker) {
            marker.remove();
            entry.markers.delete(key);
        }
    });
}

/** Centres the map on a point (zooming in if needed) and opens the popup of a marker. */
export function focus(id, latitude, longitude, zoom, key) {
    const entry = maps.get(id);
    if (!entry) return;

    entry.map.setView([latitude, longitude], Math.max(entry.map.getZoom(), zoom || 15));
    if (key) entry.markers.get(key)?.openPopup();
}

/** Fits the view to the trail only (e.g. one vehicle's path of the day among a whole fleet). */
export function fitTrail(id) {
    const entry = maps.get(id);
    if (!entry?.trail) return;

    const points = entry.trail.getLatLngs();
    if (points.length > 1) {
        entry.map.fitBounds(L.latLngBounds(points), { padding: [40, 40], maxZoom: 16, animate: false });
    }
}

export function setTrail(id, points, color) {
    const entry = maps.get(id);
    if (!entry) return;

    entry.trail?.remove();
    entry.trail = null;

    if (points && points.length > 1) {
        entry.trail = L.polyline(points.map((p) => [p.latitude, p.longitude]), {
            color: color || cssVar('--ad-primary', '#2F6FED'),
            weight: 4,
            opacity: 0.75
        }).addTo(entry.map);
    }
}

export function appendTrail(id, point, color) {
    const entry = maps.get(id);
    if (!entry) return;

    if (!entry.trail) {
        entry.trail = L.polyline([], { color: color || cssVar('--ad-primary', '#2F6FED'), weight: 4, opacity: 0.75 }).addTo(entry.map);
    }
    entry.trail.addLatLng([point.latitude, point.longitude]);
}

export function fit(id) {
    const entry = maps.get(id);
    if (entry) fitEntry(entry);
}

// ------------------------------------------------------------------ coverage areas

/** A stable colour for a vehicle without one (hash of its key). */
function fallbackColor(key) {
    const palette = ['#2F6FED', '#E8590C', '#2B8A3E', '#7048E8', '#C2255C', '#0C8599', '#E67700', '#5C940D'];
    let hash = 0;
    for (const c of String(key ?? '')) hash = ((hash << 5) - hash + c.charCodeAt(0)) | 0;
    return palette[Math.abs(hash) % palette.length];
}

/**
 * Draws the coverage areas of the vehicles: [{ key, label, color, points: [{latitude, longitude}], highlight }].
 * A highlighted area is drawn stronger (the selected vehicle); the others fade.
 */
export function setAreas(id, areas, fit) {
    const entry = maps.get(id);
    if (!entry) return;

    entry.areas?.remove();
    entry.areas = L.layerGroup().addTo(entry.map);

    const anyHighlight = (areas || []).some((a) => a.highlight);
    (areas || []).forEach((area) => {
        if (!area.points || area.points.length < 3) return;
        const color = area.color || fallbackColor(area.key);
        const strong = !anyHighlight || area.highlight;
        const polygon = L.polygon(area.points.map((p) => [p.latitude, p.longitude]), {
            color,
            weight: strong ? 3 : 1.5,
            opacity: strong ? 0.9 : 0.45,
            fillColor: color,
            fillOpacity: strong ? 0.18 : 0.06,
            interactive: !!area.label
        });
        if (area.label) {
            polygon.bindTooltip(escapeHtml(area.label), { sticky: true, direction: 'top', className: 'ad-map-area-tip' });
        }
        polygon.addTo(entry.areas);
    });

    entry.areas.eachLayer((layer) => layer.bringToBack && layer.bringToBack());
    if (fit) fitEntry(entry);
}

// ------------------------------------------------------------------ polygon editor (vehicle coverage)

function vertexIcon(color) {
    return L.divIcon({
        className: 'ad-map-vertex',
        html: `<div class="ad-map-vertex__dot" style="border-color:${color}"></div>`,
        iconSize: [16, 16],
        iconAnchor: [8, 8]
    });
}

function midpointIcon(color) {
    return L.divIcon({
        className: 'ad-map-vertex ad-map-vertex--mid',
        html: `<div class="ad-map-vertex__dot" style="border-color:${color}"></div>`,
        iconSize: [12, 12],
        iconAnchor: [6, 6]
    });
}

function redrawEditor(entry, notify) {
    const editor = entry.editor;
    if (!editor) return;

    editor.layer.clearLayers();
    const latlngs = editor.points.map((p) => L.latLng(p[0], p[1]));

    if (latlngs.length >= 3) {
        L.polygon(latlngs, { color: editor.color, weight: 3, fillColor: editor.color, fillOpacity: 0.18, interactive: false }).addTo(editor.layer);
    } else if (latlngs.length === 2) {
        L.polyline(latlngs, { color: editor.color, weight: 3, dashArray: '6 6', interactive: false }).addTo(editor.layer);
    }

    // Vertices: drag to move, click to remove.
    latlngs.forEach((latlng, index) => {
        const marker = L.marker(latlng, { icon: vertexIcon(editor.color), draggable: true, keyboard: false, zIndexOffset: 2000 })
            .addTo(editor.layer);
        marker.on('drag', (e) => {
            editor.points[index] = [e.latlng.lat, e.latlng.lng];
        });
        marker.on('dragend', () => redrawEditor(entry, true));
        marker.on('click', (e) => {
            L.DomEvent.stopPropagation(e);
            editor.points.splice(index, 1);
            redrawEditor(entry, true);
        });
    });

    // Midpoints: drag (or click) to insert a vertex between two others.
    if (latlngs.length >= 3) {
        latlngs.forEach((a, index) => {
            const b = latlngs[(index + 1) % latlngs.length];
            const mid = L.latLng((a.lat + b.lat) / 2, (a.lng + b.lng) / 2);
            const marker = L.marker(mid, { icon: midpointIcon(editor.color), draggable: true, keyboard: false, zIndexOffset: 1500 })
                .addTo(editor.layer);
            const insert = (latlng) => {
                editor.points.splice(index + 1, 0, [latlng.lat, latlng.lng]);
                redrawEditor(entry, true);
            };
            marker.on('dragend', (e) => insert(e.target.getLatLng()));
            marker.on('click', (e) => {
                L.DomEvent.stopPropagation(e);
                insert(mid);
            });
        });
    }

    if (notify && editor.dotNet) {
        editor.dotNet.invokeMethodAsync('OnAreaChanged', editor.points.map((p) => ({ latitude: p[0], longitude: p[1] })))
            .catch(() => { /* circuit gone */ });
    }
}

/**
 * Turns the map into a polygon editor: a click adds a vertex at the end, a vertex can be dragged or clicked
 * (removed), a midpoint dragged or clicked (inserted). Every change calls OnAreaChanged(points) on the .NET side.
 */
export function editArea(id, points, color, dotNet) {
    const entry = maps.get(id);
    if (!entry) return;

    stopEditArea(id);

    const editor = {
        points: (points || []).map((p) => [p.latitude, p.longitude]),
        color: color || cssVar('--ad-primary', '#2F6FED'),
        dotNet,
        layer: L.layerGroup().addTo(entry.map),
        onClick: null
    };

    editor.onClick = (e) => {
        editor.points.push([e.latlng.lat, e.latlng.lng]);
        redrawEditor(entry, true);
    };

    entry.map.on('click', editor.onClick);
    entry.map.getContainer().classList.add('ad-map--editing');
    entry.editor = editor;
    redrawEditor(entry, false);

    // Maps in dialogs and tabs are created (and dialogs animate) before the container has its final size:
    // measure again and frame the polygon being edited, twice to outlast the opening animation.
    const frame = () => {
        if (entry.editor !== editor) return;
        entry.map.invalidateSize();
        if (editor.points.length >= 2) {
            entry.map.fitBounds(L.latLngBounds(editor.points), { padding: [30, 30], maxZoom: 16, animate: false });
        } else if (editor.points.length === 1) {
            entry.map.setView(editor.points[0], Math.max(entry.map.getZoom(), 15), { animate: false });
        }
    };
    setTimeout(frame, 300);
    setTimeout(frame, 900);
}

/** Replaces the points being edited (undo, clear) without notifying back. */
export function setEditArea(id, points, color) {
    const entry = maps.get(id);
    if (!entry?.editor) return;

    entry.editor.points = (points || []).map((p) => [p.latitude, p.longitude]);
    if (color) entry.editor.color = color;
    redrawEditor(entry, false);
}

export function stopEditArea(id) {
    const entry = maps.get(id);
    if (!entry?.editor) return;

    entry.map.off('click', entry.editor.onClick);
    entry.editor.layer.remove();
    entry.map.getContainer().classList.remove('ad-map--editing');
    entry.editor = null;
}

// ------------------------------------------------------------------ pin picker (fix an address on the map)

/**
 * A draggable pin; a click on the map moves it there. Calls OnPinMoved(latitude, longitude) on the .NET side.
 */
export function pickPoint(id, latitude, longitude, dotNet) {
    const entry = maps.get(id);
    if (!entry) return;

    stopPickPoint(id);

    const marker = L.marker([latitude, longitude], {
        icon: pin(cssVar('--ad-accent', '#F59E0B'), '★'),
        draggable: true,
        keyboard: false,
        zIndexOffset: 2000
    }).addTo(entry.map);

    const report = (latlng) => dotNet.invokeMethodAsync('OnPinMoved', latlng.lat, latlng.lng).catch(() => { });
    marker.on('dragend', () => report(marker.getLatLng()));
    const onClick = (e) => {
        marker.setLatLng(e.latlng);
        report(e.latlng);
    };

    entry.map.on('click', onClick);
    entry.map.getContainer().classList.add('ad-map--editing');
    entry.picker = { marker, onClick };
    entry.map.setView([latitude, longitude], Math.max(entry.map.getZoom(), 16));
}

export function stopPickPoint(id) {
    const entry = maps.get(id);
    if (!entry?.picker) return;

    entry.map.off('click', entry.picker.onClick);
    entry.picker.marker.remove();
    entry.map.getContainer().classList.remove('ad-map--editing');
    entry.picker = null;
}

export function destroy(id) {
    const entry = maps.get(id);
    if (entry) {
        entry.map.remove();
        maps.delete(id);
    }
}
