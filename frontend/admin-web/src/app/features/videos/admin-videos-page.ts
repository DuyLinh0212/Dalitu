import { ConfirmDialogComponent } from '@dalitu/ui/confirm-dialog.component';
import { AdminTargetActionsComponent } from '../../shared/components/admin-target-actions.component';
import { ResultNoticeComponent } from '@dalitu/ui/result-notice.component';
import { CommonModule, DatePipe, DecimalPipe } from '@angular/common';
import { Component, computed, inject, signal, OnInit, HostListener, DestroyRef } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { AuthService } from '../../core/auth.service';
import { I18nService } from '../../core/i18n.service';
import { TranslatePipe } from '../../core/translate.pipe';
import {
  AdminCategory,
  AdminVideo,
  AdminVideoDetail,
  AdminVideosService
} from './admin-videos.service';
import {
  CustomSelectComponent,
  CustomSelectOption
} from '../../shared/components/custom-select/custom-select.component';

@Component({
  selector: 'app-admin-videos-page',
  standalone: true,
  imports: [AdminTargetActionsComponent, ConfirmDialogComponent, ResultNoticeComponent, CommonModule, FormsModule, DatePipe, DecimalPipe, CustomSelectComponent, TranslatePipe],
  templateUrl: './admin-videos-page.html',
  styleUrl: './admin-videos-page.scss'
})
export class AdminVideosPage implements OnInit {
  private readonly service = inject(AdminVideosService);
  private readonly destroyRef = inject(DestroyRef);
  readonly auth = inject(AuthService);
  readonly i18n = inject(I18nService);

  // Data signals
  readonly videos = signal<AdminVideo[]>([]);
  readonly categories = signal<AdminCategory[]>([]);

  // States
  readonly loading = signal(false);
  readonly detailLoading = signal(false);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly notice = signal('');

  // Filters
  readonly search = signal('');
  readonly searchTerm = signal('');
  readonly categoryFilter = signal('all');
  readonly statusFilter = signal('all');
  readonly visibilityFilter = signal('all');
  readonly timeFilter = signal('all');

  // Sorting
  readonly sortBy = signal<string>('createdAt');
  readonly sortDescending = signal<boolean>(true);

  // Filter Options for CustomSelect
  readonly categoryOptions = computed<CustomSelectOption[]>(() => [
    { value: 'all', label: this.i18n.t('common.all') },
    ...this.categories().map(cat => ({ value: cat.categoryId, label: cat.name }))
  ]);

  readonly statusOptions = computed<CustomSelectOption[]>(() => [
    { value: 'all', label: this.i18n.t('common.all') },
    { value: 'published', label: this.i18n.t('videos.badge.approved') },
    { value: 'pending', label: this.i18n.t('videos.badge.pending') },
    { value: 'processing', label: this.i18n.t('videos.badge.processing') },
    { value: 'blocked', label: `${this.i18n.t('videos.badge.violation')} / ${this.i18n.t('videos.badge.hidden')}` },
    { value: 'hidden', label: this.i18n.t('videos.badge.hidden') }
  ]);

  readonly visibilityOptions = computed<CustomSelectOption[]>(() => [
    { value: 'all', label: this.i18n.t('common.all') },
    { value: 'public', label: this.i18n.t('videos.public') },
    { value: 'unlisted', label: this.i18n.t('videos.unlisted') },
    { value: 'private', label: this.i18n.t('videos.private') }
  ]);

  readonly timeOptions = computed<CustomSelectOption[]>(() => [
    { value: 'all', label: this.i18n.t('common.all') },
    { value: 'today', label: this.i18n.t('videos.today') },
    { value: '7days', label: this.i18n.t('videos.last7Days') },
    { value: '30days', label: this.i18n.t('videos.last30Days') },
    { value: 'thisYear', label: this.i18n.t('videos.thisYear') }
  ]);

  // Pagination
  readonly page = signal(1);
  readonly pageSize = signal(6); // Exactly 6 per page as in Image 2
  readonly total = signal(0);

  // Dropdown action menus & Modals
  private menuAnchor: HTMLElement | null = null;
  private menuAnchorTop = 0;
  private menuAnchorLeft = 0;
  readonly menuPosition = signal({ top: 0, left: 0 });
  readonly activeMenuId = signal<string | null>(null);
  readonly showPreviewModal = signal(false);
  readonly previewVideo = signal<AdminVideo | null>(null);
  readonly previewDetail = signal<AdminVideoDetail | null>(null);

  readonly showEditModal = signal(false);
  readonly editingVideo = signal<AdminVideo | null>(null);
  readonly editTitle = signal('');
  readonly editDescription = signal('');
  readonly editCategoryId = signal('');
  readonly editReason = signal('');

  readonly showStatsModal = signal(false);
  readonly statsVideo = signal<AdminVideo | null>(null);

  readonly showActionModal = signal(false);
  readonly actionModalType = signal<'hide' | 'unhide' | 'remove' | 'restore' | null>(null);
  readonly actionModalVideo = signal<AdminVideo | null>(null);
  readonly actionModalReason = signal('');
  readonly notifyOwner = signal(true);


  // Permissions
  readonly editLoading = signal(false);
  private editGeneration = 0;
  readonly canEdit = computed(() => this.auth.hasPermission('video.edit_metadata'));
  readonly canHide = computed(() => this.auth.hasPermission('video.hide'));
  readonly canUnhide = computed(() => this.auth.hasPermission('video.unhide'));
  readonly canRemove = computed(() => this.auth.hasPermission('video.remove'));
  readonly canRestore = computed(() => this.auth.hasPermission('video.restore'));
  readonly canPermanentlyDelete = computed(() => this.auth.user()?.role === 'super_admin');
  readonly selectedVideos = signal<ReadonlyMap<string, string>>(new Map());
  readonly selectedOnPage = computed(() => this.videos().filter(video => this.selectedVideos().has(video.videoId)).length);
  readonly deletePreviewTitles = computed(() => [...this.selectedVideos().values()].slice(0, 10));
  readonly showDeleteDialog = signal(false);
  readonly deletePassword = signal('');
  readonly deleteError = signal('');
  readonly deleteFailures = signal<{ title: string; message: string }[]>([]);
  readonly deleteProgress = signal<{ processed: number; total: number } | null>(null);

  // Computed Pagination
  readonly pageCount = computed(() => Math.max(1, Math.ceil(this.total() / this.pageSize())));
  readonly showingStart = computed(() => this.total() === 0 ? 0 : (this.page() - 1) * this.pageSize() + 1);
  readonly showingEnd = computed(() => Math.min(this.page() * this.pageSize(), this.total()));

  // Visible page numbers matching: < 1 2 3 4 5 ... 2.072 >
  readonly visiblePages = computed(() => {
    const current = this.page();
    const max = this.pageCount();
    const pages: (number | string)[] = [];

    if (max <= 7) {
      for (let i = 1; i <= max; i++) pages.push(i);
    } else {
      if (current <= 4) {
        for (let i = 1; i <= 5; i++) pages.push(i);
        pages.push('...');
        pages.push(max);
      } else if (current >= max - 3) {
        pages.push(1);
        pages.push('...');
        for (let i = max - 4; i <= max; i++) pages.push(i);
      } else {
        pages.push(1);
        pages.push('...');
        pages.push(current - 1);
        pages.push(current);
        pages.push(current + 1);
        pages.push('...');
        pages.push(max);
      }
    }
    return pages;
  });

  constructor() {
    const closeOnScroll = (event: Event) => {
      // Keep scrolling inside the floating menu usable, but close it when its anchor moves.
      if (event.target instanceof Element && event.target.closest('.dropdown-menu')) return;
      const current = this.menuAnchor?.getBoundingClientRect();
      if (current && (current.top !== this.menuAnchorTop || current.left !== this.menuAnchorLeft)) this.closeActionMenu();
    };
    document.addEventListener('scroll', closeOnScroll, true);
    this.destroyRef.onDestroy(() => document.removeEventListener('scroll', closeOnScroll, true));
  }

  ngOnInit(): void {
    this.loadCategories();
    this.load();
  }

  loadCategories(): void {
    this.service.getCategories().subscribe({
      next: cats => this.categories.set(cats),
      error: () => {}
    });
  }

  toggleSort(column: string): void {
    if (this.sortBy() === column) {
      this.sortDescending.update(d => !d);
    } else {
      this.sortBy.set(column);
      this.sortDescending.set(true);
    }
    this.load(1);
  }

  setCategory(val: string): void {
    this.categoryFilter.set(val);
    this.applyFilters();
  }

  setStatus(val: string): void {
    this.statusFilter.set(val);
    this.applyFilters();
  }

  setVisibility(val: string): void {
    this.visibilityFilter.set(val);
    this.applyFilters();
  }

  setTime(val: string): void {
    this.timeFilter.set(val);
    this.applyFilters();
  }

  load(page = this.page()): void {
    this.loading.set(true);
    this.error.set('');
    this.page.set(page);

    this.service
      .getVideos({
        search: this.searchTerm(),
        status: this.statusFilter(),
        visibility: this.visibilityFilter(),
        categoryId: this.categoryFilter() !== 'all' ? this.categoryFilter() : undefined,
        timeRange: this.timeFilter() !== 'all' ? this.timeFilter() : undefined,
        sortBy: this.sortBy(),
        sortDescending: this.sortDescending(),
        page,
        pageSize: this.pageSize()
      })
      .subscribe({
        next: result => {
          if (result && result.items) {
            const lastPage = Math.max(1, Math.ceil(result.total / this.pageSize()));
            if (page > lastPage) {
              this.load(lastPage);
              return;
            }
            const enriched = result.items.map(v => ({
              ...v,
              durationFormatted: v.durationFormatted || this.formatDuration(v.duration),
              categoryName: v.categoryName || null,
              channelSubscribers: this.formatSubscriberCount(v.channelSubscriberCount),
              reportCount: v.reportCount ?? 0
            }));
            this.videos.set(enriched);
            this.total.set(result.total ?? enriched.length);
          } else {
            this.videos.set([]);
            this.total.set(0);
          }
          this.loading.set(false);
        },
        error: err => {
          this.videos.set([]);
          this.total.set(0);
          this.error.set(`${this.i18n.t('videos.loadError')}: ${err?.error?.detail || err?.message || this.i18n.t('common.connectionError')}`);
          this.loading.set(false);
        }
      });
  }

  applyFilters(): void {
    this.searchTerm.set(this.search().trim());
    this.load(1);
  }

  resetFilters(): void {
    this.search.set('');
    this.searchTerm.set('');
    this.categoryFilter.set('all');
    this.statusFilter.set('all');
    this.visibilityFilter.set('all');
    this.timeFilter.set('all');
    this.sortBy.set('createdAt');
    this.sortDescending.set(true);
    this.load(1);
  }

  toggleActionMenu(videoId: string, event: MouseEvent): void {
    event.stopPropagation();
    this.menuAnchor = event.currentTarget as HTMLElement;
    const rect = this.menuAnchor.getBoundingClientRect();
    this.menuAnchorTop = rect.top;
    this.menuAnchorLeft = rect.left;
    this.menuPosition.set({ top: Math.max(8, Math.min(rect.bottom + 4, window.innerHeight - 280)), left: Math.max(8, Math.min(rect.right - 210, window.innerWidth - 218)) });
    if (this.activeMenuId() === videoId) {
      this.activeMenuId.set(null);
    } else {
      this.activeMenuId.set(videoId);
    }
  }

  @HostListener('window:resize')
  @HostListener('document:click')
  closeActionMenu(): void {
    this.activeMenuId.set(null);
  }

  // Preview Modal
  openPreview(video: AdminVideo): void {
    this.activeMenuId.set(null);
    this.previewVideo.set(video);
    this.previewDetail.set(null);
    this.detailLoading.set(true);
    this.showPreviewModal.set(true);

    this.service.getVideo(video.videoId).subscribe({
      next: detail => {
        if (this.previewVideo()?.videoId !== video.videoId) return;
        this.previewDetail.set(detail);
        this.detailLoading.set(false);
      },
      error: () => {
        if (this.previewVideo()?.videoId !== video.videoId) return;
        this.previewDetail.set(null);
        this.error.set(this.i18n.t('videos.updateError'));
        this.detailLoading.set(false);
      }
    });
  }

  closePreview(): void {
    this.showPreviewModal.set(false);
    this.previewVideo.set(null);
    this.previewDetail.set(null);
  }

  // Stats Modal
  openStats(video: AdminVideo): void {
    this.activeMenuId.set(null);
    this.statsVideo.set(video);
    this.showStatsModal.set(true);
  }

  closeStats(): void {
    this.showStatsModal.set(false);
    this.statsVideo.set(null);
  }

  // Edit Metadata Modal
  openEdit(video: AdminVideo): void {
    if (!this.canEdit()) return;
    this.editLoading.set(true);
    this.activeMenuId.set(null);
    this.editingVideo.set(video);
    this.editTitle.set(video.title);
    this.editDescription.set('');
    this.editCategoryId.set(video.categoryId ?? '');
    this.editReason.set('');
    this.showEditModal.set(true);

    const generation = ++this.editGeneration;
    // Fetch existing description if available
    this.service.getVideo(video.videoId).subscribe({
      next: detail => {
        if (generation !== this.editGeneration || this.editingVideo()?.videoId !== video.videoId) return;
        this.editDescription.set(detail.description ?? '');
        this.editCategoryId.set(detail.categoryId ?? '');
        this.editLoading.set(false);
      },
      error: () => { if (generation === this.editGeneration) this.error.set(this.i18n.t('videos.updateError')); }
    });
  }

  closeEdit(): void {
    ++this.editGeneration;
    this.showEditModal.set(false);
    this.editingVideo.set(null);
  }

  saveEdit(): void {
    const video = this.editingVideo();
    const reason = this.editReason().trim();
    if (!video || reason.length < 3 || this.busy() || this.editLoading() || !this.canEdit()) return;

    this.busy.set(true);
    this.error.set('');

    this.service
      .updateVideo(video.videoId, {
        title: this.editTitle().trim(),
        description: this.editDescription().trim(),
        categoryId: this.editCategoryId() || undefined,
        clearCategory: !this.editCategoryId(),
        reason
      })
      .subscribe({
        next: () => {
          this.busy.set(false);
          this.closeEdit();
          this.notice.set(this.i18n.t('videos.updateSuccess'));
          setTimeout(() => this.notice.set(''), 4000);
          this.load();
        },
        error: err => {
          this.busy.set(false);
          this.error.set(err?.error?.message || this.i18n.t('videos.updateError'));
        }
      });
  }

  // Action Modal (Hide, Remove, Restore)
  private allowedAction(action: string): boolean {
    return ({ hide: this.canHide(), unhide: this.canUnhide(), remove: this.canRemove(), restore: this.canRestore() } as Record<string, boolean>)[action] ?? false;
  }

  openAction(action: 'hide' | 'unhide' | 'remove' | 'restore', video: AdminVideo): void {
    if (!this.allowedAction(action)) return;
    this.activeMenuId.set(null);
    this.actionModalType.set(action);
    this.actionModalVideo.set(video);
    this.actionModalReason.set('');
    this.notifyOwner.set(true);
    this.showActionModal.set(true);
  }

  closeAction(): void {
    this.showActionModal.set(false);
    this.actionModalType.set(null);
    this.actionModalVideo.set(null);
  }

  selectVideos(videos: AdminVideo[], selected: boolean): void {
    this.selectedVideos.update(current => {
      const next = new Map(current);
      for (const video of videos) {
        if (!selected) next.delete(video.videoId);
        else next.set(video.videoId, video.title);
      }
      return next;
    });
  }

  clearVideoSelection(): void {
    this.selectedVideos.set(new Map());
    this.deleteFailures.set([]);
  }

  openDeleteDialog(): void {
    if (!this.canPermanentlyDelete() || !this.selectedVideos().size || this.busy()) return;
    this.deletePassword.set('');
    this.deleteError.set('');
    this.deleteFailures.set([]);
    this.showDeleteDialog.set(true);
  }

  closeDeleteDialog(): void {
    if (this.busy()) return;
    this.deletePassword.set('');
    this.deleteError.set('');
    this.showDeleteDialog.set(false);
  }

  submitPermanentDelete(): void {
    const selected = this.selectedVideos();
    const password = this.deletePassword();
    if (!this.canPermanentlyDelete() || !selected.size || !password || this.busy()) return;

    this.busy.set(true);
    this.deletePassword.set('');
    this.deleteError.set('');
    this.deleteFailures.set([]);
    this.notice.set('');
    this.deleteProgress.set({ processed: 0, total: selected.size });
    const remaining = new Map(selected);
    const failures: { title: string; message: string }[] = [];

    const finish = () => {
      this.selectedVideos.set(remaining);
      this.deleteFailures.set(failures);
      this.deleteProgress.set(null);
      this.busy.set(false);
      const completed = selected.size - remaining.size;
      if (completed) {
        this.notice.set(this.i18n.format('videos.deleteSuccess', { count: completed }));
        this.load();
      }
    };

    this.service.permanentlyDelete([...selected.keys()], password).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: results => {
        for (const result of results) {
          if (result.status === 'deleted' || result.status === 'already_absent') remaining.delete(result.videoId);
          else failures.push({
            title: selected.get(result.videoId) ?? result.videoId,
            message: this.i18n.t(result.status === 'storage_failed' ? 'videos.deleteStorageFailed' : 'videos.deleteFailed')
          });
        }
        this.deleteProgress.update(progress => progress && { ...progress, processed: progress.processed + results.length });
      },
      complete: () => {
        if (this.destroyRef.destroyed) return;
        finish();
        this.closeDeleteDialog();
      },
      error: err => {
        finish();
        const key = ({
          VIDEO_DELETE_PASSWORD_INVALID: 'videos.deletePasswordInvalid',
          VIDEO_DELETE_UNCONFIGURED: 'videos.deleteUnconfigured',
          RATE_LIMIT_EXCEEDED: 'videos.deleteRateLimit'
        } as Record<string, string>)[err?.error?.code] ?? 'videos.deleteInterrupted';
        this.deleteError.set(this.i18n.t(key));
      }
    });
  }

  submitAction(): void {
    const action = this.actionModalType();
    const video = this.actionModalVideo();
    const reason = this.actionModalReason().trim();

    if (!action || !video || reason.length < 3 || this.busy() || !this.allowedAction(action)) return;

    this.busy.set(true);
    this.error.set('');

    this.service
      .videoAction(video.videoId, action, {
        reason,
        notifyOwner: this.notifyOwner()
      })
      .subscribe({
        next: () => {
          this.busy.set(false);
          this.closeAction();
          this.notice.set(this.i18n.format('videos.actionSuccess', { action: this.actionLabel(action) }));
          setTimeout(() => this.notice.set(''), 4000);
          this.load();
        },
        error: err => {
          this.busy.set(false);
          this.error.set(err?.error?.message || this.i18n.t('videos.actionError'));
        }
      });
  }

  exportData(): void {
    if (!this.auth.hasPermission('video.export') || this.busy()) return;
    this.busy.set(true);
    this.service.getVideos({search: this.searchTerm(), status: this.statusFilter(), visibility: this.visibilityFilter(),
      categoryId: this.categoryFilter() !== 'all' ? this.categoryFilter() : undefined,
      timeRange: this.timeFilter() !== 'all' ? this.timeFilter() : undefined,
      sortBy: this.sortBy(), sortDescending: this.sortDescending()}, true).subscribe({
      next: result => { this.service.exportCsv(result.items); this.busy.set(false); },
      error: () => { this.busy.set(false); this.error.set(this.i18n.t('videos.actionError')); }
    });
  }

  // Pagination navigation
  setPage(p: number | string): void {
    if (typeof p !== 'number') return;
    if (p < 1 || p > this.pageCount() || p === this.page()) return;
    this.load(p);
  }

  prevPage(): void {
    if (this.page() > 1) this.load(this.page() - 1);
  }

  nextPage(): void {
    if (this.page() < this.pageCount()) this.load(this.page() + 1);
  }

  // Helpers
  formatNumber(val: number): string {
    return new Intl.NumberFormat(this.dateLocale()).format(val || 0);
  }

  formatShort(num: number): string {
    if (!num) return '0';
    return new Intl.NumberFormat(this.dateLocale(), { notation: 'compact', maximumFractionDigits: 1 }).format(num);
  }

  actionLabel(action: string): string {
    const map: Record<string, string> = {
      hide: this.i18n.t('videos.hide'),
      unhide: this.i18n.t('videos.unhide'),
      remove: this.i18n.t('videos.remove'),
      restore: this.i18n.t('videos.restore')
    };
    return map[action] ?? action;
  }

  auditActionLabel(action: string): string {
    const keyByAction: Record<string, string> = {
      'admin.video.hide': 'videos.audit.hide',
      'admin.video.unhide': 'videos.audit.unhide',
      'admin.video.remove': 'videos.audit.remove',
      'admin.video.restore': 'videos.audit.restore',
      'admin.video.edit_metadata': 'videos.audit.editMetadata',
    };
    const key = keyByAction[action];
    return key ? this.i18n.t(key) : action;
  }

  statsStatusLabel(): string {
    const video = this.statsVideo();
    return video
      ? this.statusBadge(video.status, video.moderationStatus).label
      : this.i18n.t('common.unknown');
  }

  formatSubscriberCount(count?: number): string {
    if (!count || count <= 0) return this.i18n.t('videos.noSubscribers');
    if (count >= 1_000_000) return this.i18n.format('videos.subscriberCountShort', { count: (count / 1_000_000).toFixed(1).replace('.0', ''), unit: this.i18n.t('videos.millionShort') });
    if (count >= 1_000) return this.i18n.format('videos.subscriberCountShort', { count: (count / 1_000).toFixed(1).replace('.0', ''), unit: this.i18n.t('videos.thousandShort') });
    return this.i18n.format('videos.subscriberCount', { count });
  }

  formatDuration(seconds?: number): string {
    if (!seconds || seconds <= 0) return '00:00';
    const hrs = Math.floor(seconds / 3600);
    const mins = Math.floor((seconds % 3600) / 60);
    const secs = seconds % 60;
    if (hrs > 0) {
      return `${hrs}:${mins.toString().padStart(2, '0')}:${secs.toString().padStart(2, '0')}`;
    }
    return `${mins.toString().padStart(2, '0')}:${secs.toString().padStart(2, '0')}`;
  }

  categoryClass(categoryName?: string | null): string {
    if (!categoryName) return 'cat-default';
    const lower = categoryName.toLowerCase();
    if (lower.includes('công nghệ') || lower.includes('tech')) return 'cat-tech';
    if (lower.includes('du lịch') || lower.includes('travel')) return 'cat-travel';
    if (lower.includes('âm nhạc') || lower.includes('music')) return 'cat-music';
    if (lower.includes('ẩm thực') || lower.includes('food')) return 'cat-food';
    if (lower.includes('giáo dục') || lower.includes('học') || lower.includes('study')) return 'cat-edu';
    if (lower.includes('game')) return 'cat-game';
    if (lower.includes('giải trí') || lower.includes('entertainment')) return 'cat-entertainment';
    if (lower.includes('thể thao') || lower.includes('sport') || lower.includes('football')) return 'cat-sports';
    if (lower.includes('tin tức') || lower.includes('news')) return 'cat-news';
    if (lower.includes('trẻ em') || lower.includes('kids')) return 'cat-kids';
    if (lower.includes('hài hước') || lower.includes('comedy')) return 'cat-comedy';
    return 'cat-default';
  }

  statusBadge(status: string, moderationStatus?: string): { label: string; cls: string; icon: string } {
    if (moderationStatus === 'rejected') {
      return { label: this.i18n.t('videos.badge.violation'), cls: 'status-violation', icon: 'alert' };
    }
    if (status === 'blocked') {
      return { label: this.i18n.t('videos.badge.hidden'), cls: 'status-hidden', icon: 'eye-off' };
    }
    if (status === 'processing') {
      return { label: this.i18n.t('videos.badge.processing'), cls: 'status-processing', icon: 'sync' };
    }
    if (status === 'deleted') {
      return { label: this.i18n.t('videos.badge.deleted'), cls: 'status-hidden', icon: 'eye-off' };
    }
    if (status === 'failed') {
      return { label: this.i18n.t('videos.badge.failed'), cls: 'status-pending', icon: 'alert' };
    }
    if (moderationStatus === 'pending') {
      return { label: this.i18n.t('videos.badge.pending'), cls: 'status-pending', icon: 'clock' };
    }
    if (moderationStatus === 'approved' || status === 'published') {
      return { label: this.i18n.t('videos.badge.approved'), cls: 'status-approved', icon: 'check' };
    }
    return { label: this.i18n.t('videos.badge.active'), cls: 'status-approved', icon: 'check' };
  }

  visibilityBadge(visibility: string): { label: string; cls: string; icon: string } {
    switch (visibility?.toLowerCase()) {
      case 'public':
        return { label: this.i18n.t('videos.public'), cls: 'vis-public', icon: 'globe' };
      case 'unlisted':
        return { label: this.i18n.t('videos.unlisted'), cls: 'vis-unlisted', icon: 'link' };
      case 'private':
        return { label: this.i18n.t('videos.private'), cls: 'vis-private', icon: 'lock' };
      default:
        return { label: this.i18n.t('videos.public'), cls: 'vis-public', icon: 'globe' };
    }
  }

  dateLocale(): string {
    return this.i18n.currentLang() === 'vi' ? 'vi-VN' : 'en-US';
  }

  getInitials(name: string): string {
    if (!name) return 'K';
    const words = name.trim().split(/\s+/);
    if (words.length >= 2) {
      return (words[0][0] + words[words.length - 1][0]).toUpperCase();
    }
    return name.slice(0, 2).toUpperCase();
  }
}
