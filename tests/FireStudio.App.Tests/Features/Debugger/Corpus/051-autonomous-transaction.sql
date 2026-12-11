-- run: execute procedure log_autonomous('hello')
create procedure log_autonomous (m varchar(100))
as
begin
  in autonomous transaction do
    insert into log (seq, msg) values (1, :m);
end
