(function () {
  const cfg = window.GOTS_MAP || {};
  mapboxgl.accessToken = cfg.token;
  const map = new mapboxgl.Map({
    container: "picker-map",
    style: cfg.style,
    projection: "mercator",
    // Between the two cities, wide enough to show both; searching or tapping zooms in.
    center: [-93.185, 44.965],
    zoom: 10.2
  });
  map.addControl(new mapboxgl.NavigationControl({ showCompass: false }), "top-right");

  let marker = null;
  let selectedLat = null;
  let selectedLng = null;

  function setLocation(lat, lng, label) {
    selectedLat = lat;
    selectedLng = lng;
    if (marker) {
      marker.remove();
    }
    marker = new mapboxgl.Marker({ color: "#ea580c" }).setLngLat([lng, lat]).addTo(map);
    document.getElementById("location-status").textContent = label || `Selected: ${lat.toFixed(5)}, ${lng.toFixed(5)}`;
  }

  map.on("click", (e) => {
    setLocation(e.lngLat.lat, e.lngLat.lng);
  });

  let searchTimer = null;
  document.getElementById("address-search").addEventListener("input", (e) => {
    const query = e.target.value.trim();
    clearTimeout(searchTimer);
    if (query.length < 4) return;
    searchTimer = setTimeout(async () => {
      try {
        // POST so the typed address isn't written into a URL (and so into server logs).
        const res = await fetch("/api/geocode/lookup", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ q: query })
        });
        if (!res.ok) return;
        const result = await res.json();
        map.flyTo({ center: [result.lng, result.lat], zoom: 15 });
        setLocation(result.lat, result.lng, result.displayName);
      } catch (err) {
        // silent -- user can still tap the map
      }
    }, 500);
  });

  const form = document.getElementById("report-form");
  const errorEl = document.getElementById("form-error");

  form.addEventListener("submit", async (e) => {
    e.preventDefault();
    errorEl.style.display = "none";

    if (selectedLat === null || selectedLng === null) {
      errorEl.textContent = "Please select a location on the map or search for an address.";
      errorEl.style.display = "block";
      return;
    }

    const formData = new FormData(form);
    formData.set("Lat", selectedLat);
    formData.set("Lng", selectedLng);

    const turnstileResponse = document.querySelector('[name="cf-turnstile-response"]');
    if (turnstileResponse) {
      formData.set("CaptchaToken", turnstileResponse.value);
    }

    const submitBtn = form.querySelector("button[type=submit]");
    submitBtn.disabled = true;
    submitBtn.textContent = "Submitting…";

    try {
      const res = await fetch("/api/reports", { method: "POST", body: formData });
      if (!res.ok) {
        const body = await res.json().catch(() => ({}));
        throw new Error(body.error || "Something went wrong submitting your report.");
      }
      const result = await res.json();
      window.location.href = `/report/confirmation?showPoliceLink=${result.showPoliceLink}&city=${encodeURIComponent(result.city || "minneapolis")}`;
    } catch (err) {
      errorEl.textContent = err.message;
      errorEl.style.display = "block";
      submitBtn.disabled = false;
      submitBtn.textContent = "Submit report";
    }
  });
})();
