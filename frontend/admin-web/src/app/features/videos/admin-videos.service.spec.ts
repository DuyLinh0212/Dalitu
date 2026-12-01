import { HttpHeaders, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed, fakeAsync, tick } from '@angular/core/testing';
import { I18nService } from '../../core/i18n.service';
import { RuntimeConfig } from '../../core/runtime-config';
import { AdminVideosService } from './admin-videos.service';

describe('AdminVideosService permanent deletion', () => {
  const endpoint = 'https://api.example.test/api/v1/admin/videos/permanent-delete';
  const password = 'test-only-password';
  const videoIds = Array.from({ length: 45 }, (_, index) => `video-${index + 1}`);
  let service: AdminVideosService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: RuntimeConfig, useValue: { apiBaseUrl: 'https://api.example.test/api/v1' } },
        { provide: I18nService, useValue: {} }
      ]
    });
    service = TestBed.inject(AdminVideosService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('submits the entire selection in order and emits each batch of results', () => {
    const completed: string[] = [];
    service.permanentlyDelete(videoIds, password).subscribe(results => {
      completed.push(...results.map(result => result.videoId));
    });

    for (const batch of [videoIds.slice(0, 20), videoIds.slice(20, 40), videoIds.slice(40)]) {
      const request = http.expectOne(endpoint);
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual({ videoIds: batch, password });
      http.expectNone(endpoint);
      request.flush(batch.map(videoId => ({ videoId, status: 'deleted' })));
    }

    expect(completed).toEqual(videoIds);
  });

  it('waits for Retry-After before retrying a rate-limited batch', fakeAsync(() => {
    service.permanentlyDelete(videoIds.slice(0, 21), password).subscribe();
    http.expectOne(endpoint).flush({ code: 'RATE_LIMIT_EXCEEDED' }, {
      status: 429,
      statusText: 'Too Many Requests',
      headers: new HttpHeaders({ 'Retry-After': '2' })
    });
    tick(1999);
    http.expectNone(endpoint);
    tick(1);

    const retry = http.expectOne(endpoint);
    expect(retry.request.body).toEqual({ videoIds: videoIds.slice(0, 20), password });
    retry.flush([]);
    const next = http.expectOne(endpoint);
    expect(next.request.body.videoIds).toEqual(videoIds.slice(20, 21));
    next.flush([]);
  }));

  it('stops sending batches when the password is rejected', () => {
    const failed = jasmine.createSpy('failed');
    service.permanentlyDelete(videoIds, password).subscribe({ error: failed });
    http.expectOne(endpoint).flush({ code: 'VIDEO_DELETE_PASSWORD_INVALID' }, {
      status: 403,
      statusText: 'Forbidden'
    });
    expect(failed).toHaveBeenCalledTimes(1);
    http.expectNone(endpoint);
  });
});
