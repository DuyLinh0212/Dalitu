const renderOrigins = Object.freeze({
  "dalitu.app": "https://hutube-web.onrender.com",
  "admin.dalitu.app": "https://hutube-admin.onrender.com",
});

export default {
  async fetch(request) {
    const url = new URL(request.url);
    if (request.method !== "GET" && request.method !== "HEAD") {
      return new Response(null, { status: 405, headers: { Allow: "GET, HEAD" } });
    }

    if (url.hostname === "www.dalitu.app") {
      url.protocol = "https:";
      url.host = "dalitu.app";
      return Response.redirect(url, 308);
    }

    const origin = Object.hasOwn(renderOrigins, url.hostname) && renderOrigins[url.hostname];
    if (!origin) return new Response(null, { status: 404 });

    const target = new URL(origin);
    target.pathname = url.pathname;
    target.search = url.search;

    const headers = new Headers();
    for (const name of ["accept", "range", "if-range", "if-none-match", "if-modified-since"]) {
      if (request.headers.has(name)) headers.set(name, request.headers.get(name));
    }

    return fetch(target, { method: request.method, headers, redirect: "manual" });
  },
};
